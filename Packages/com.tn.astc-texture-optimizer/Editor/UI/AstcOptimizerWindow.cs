using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// Optimizer ウィンドウ（Phase 3b-2 の最小版）。Project ウィンドウで選択した素材を解析ジョブで解析し、
    /// 進捗・結果・比較ビューを表示する。ウィンドウを開いただけでは解析・インポートしない。
    /// 解析ジョブは <see cref="AnalysisJobRunner"/> が持つので、ウィンドウを閉じても続き、開き直すと同じジョブを表示する。
    /// 結果はメモリ内のみ（domain reload 後は Resume で、処理 0 回で表示し直せる）。
    /// </summary>
    public sealed class AstcOptimizerWindow : EditorWindow
    {
        private const double BytesPerMiB = 1048576.0;
        private const string TimeFormat = @"hh\:mm\:ss";
        private const float DefaultWidth = 1100f;
        private const float DefaultHeight = 600f;
        private const float MinimumWidth = 560f;

        /// <summary>「画質の基準」の選択肢（表示順）と、その表示名。enum の値は変えずに日本語で見せる。</summary>
        private static readonly QualityProfileKind[] ProfileKinds = { QualityProfileKind.Strict, QualityProfileKind.Standard, QualityProfileKind.Loose };

        private static readonly string[] ProfileNames = { "厳しめ（画質優先）", "標準", "緩め（容量優先）" };

        private static readonly IReadOnlyList<OptimizationResult> NoResults = Array.Empty<OptimizationResult>();

        private AndroidEnvironmentReport _environment;
        private AnalysisJobState _lastState;
        private QualityProfileKind _profile = QualityProfileKind.Standard;
        private List<string> _excluded = new List<string>();
        private string _message;

        /// <summary>_message が「解析を始めた・再開した」の知らせか（ジョブが終わったら消す）。</summary>
        private bool _isJobMessage;
        private Vector2 _scroll;

        /// <summary>キャッシュの件数と容量（開いたとき・ジョブが変わったとき・削除の後だけ数え直す）。</summary>
        private CacheStatistics _cacheStatistics;

        [MenuItem("Tools/ASTC Texture Optimizer")]
        private static void InspectorOpen()
        {
            bool isFirstOpen = !HasOpenInstances<AstcOptimizerWindow>();
            AstcOptimizerWindow window = GetWindow<AstcOptimizerWindow>(false, "ASTC Optimizer", true);
            window.minSize = new Vector2(MinimumWidth, 300f);

            // 新しく開くときだけ、結果の 1 行が収まる幅にする（ユーザーが変えた大きさや、ドッキング後は変えない）。
            bool isNarrow = window.position.width < DefaultWidth;
            if (isFirstOpen && isNarrow && !window.docked)
            {
                Rect position = window.position;
                window.position = new Rect(position.x, position.y, DefaultWidth, Mathf.Max(position.height, DefaultHeight));
            }
        }

        private void OnEnable()
        {
            // 設定の読み取りだけ（圧縮・インポートはしない）。
            _environment = AndroidEnvironmentValidator.Validate();
            _lastState = AnalysisJobRunner.LoadLastState();
            AnalysisJobRunner.Changed += OnJobChanged;
            RefreshCacheStatistics();

            // 開き直し・domain reload の後は、以前の操作の知らせを残さない（実行中のジョブがあれば残す）。
            if (!AnalysisJobRunner.IsRunning)
            {
                _message = null;
                _isJobMessage = false;
            }
        }

        private void OnDisable()
        {
            AnalysisJobRunner.Changed -= OnJobChanged;
        }

        private static IReadOnlyList<OptimizationResult> Results => AnalysisJobRunner.Current?.Results ?? NoResults;

        private void OnGUI()
        {
            DrawJob();
            DrawEnvironment();
            DrawSettings();
            DrawCache();
            DrawSummary();
            DrawResults();
        }

        private void OnJobChanged()
        {
            if (!AnalysisJobRunner.IsRunning)
            {
                _lastState = AnalysisJobRunner.LoadLastState();
                ClearJobMessage();
                RefreshCacheStatistics();
            }

            Repaint();
        }

        private void ClearJobMessage()
        {
            if (_isJobMessage)
            {
                _message = null;
                _isJobMessage = false;
            }
        }

        private void DrawJob()
        {
            AnalysisJob job = AnalysisJobRunner.Current;
            if (job != null && job.IsActive)
            {
                DrawActiveJob(job);
                return;
            }

            if (_lastState == null || !_lastState.CanResume)
            {
                return;
            }

            string kind = _lastState.status == AnalysisJobStatus.Cancelled ? "キャンセル" : "中断";
            EditorGUILayout.HelpBox(
                $"前回の解析は{kind}されています: {_lastState.reason}\n"
                + $"処理済み {_lastState.processedCount} / {_lastState.guids.Count} 件。Resume で、評価済みの候補を再利用して続きを処理します。",
                MessageType.Warning);
            using (new EditorGUI.DisabledScope(!CanAnalyze()))
            {
                if (GUILayout.Button("Resume（続きから解析）"))
                {
                    OnResumeClicked();
                }
            }
        }

        private void DrawActiveJob(AnalysisJob job)
        {
            Rect bar = GUILayoutUtility.GetRect(18f, 18f, "TextField");
            bool isRejudge = job.Mode == AnalysisJobMode.Rejudge;
            string action = isRejudge ? "再判定中" : "解析中";
            EditorGUI.ProgressBar(bar, job.Progress, $"{action} {job.Progress * 100f:0}%（{job.ProcessedCount} / {job.TotalCount} 件を処理済み）");
            string counts = isRejudge
                ? $"判定 {job.CachedCount} / 未解析 {job.NotAnalyzedCount} / 失敗 {job.FailedCount} / スキップ {job.SkippedCount}"
                : $"キャッシュ再利用 {job.CachedCount} / 今回解析 {job.AnalyzedCount} / 失敗 {job.FailedCount} / スキップ {job.SkippedCount} / 中断 {job.InterruptedCount}";
            EditorGUILayout.LabelField(counts, EditorStyles.miniLabel);

            string path = job.CurrentAssetPath ?? "-";
            string usage = job.CurrentUsage.HasValue && job.CurrentUsage.Value != TextureUsage.NotApplicable ? job.CurrentUsage.Value.ToString() : "判定前";
            EditorGUILayout.LabelField(new GUIContent($"現在: {path}（{usage}）", path), EditorStyles.miniLabel);
            EditorGUILayout.LabelField($"処理: {job.CurrentStage ?? "-"}{DescribeCandidate(job)}", EditorStyles.miniLabel);

            double? remaining = job.EstimateRemainingSeconds();
            string eta = remaining.HasValue ? "推定 " + TimeSpan.FromSeconds(remaining.Value).ToString(TimeFormat) : "計算中";
            EditorGUILayout.LabelField($"経過 {job.Elapsed.ToString(TimeFormat)} / 残り {eta}", EditorStyles.miniLabel);

            if (job.Status == AnalysisJobStatus.Cancelling)
            {
                EditorGUILayout.HelpBox("キャンセル待機中（現在の処理の終了待ち）", MessageType.Info);
                return;
            }

            if (GUILayout.Button("Cancel"))
            {
                OnCancelClicked();
            }
        }

        /// <summary>処理中のテクスチャで最後に評価を始めた候補（評価数 / 上限）。</summary>
        private static string DescribeCandidate(AnalysisJob job)
        {
            AnalysisProgressInfo info = job.LastProgress;
            bool isCurrent = info != null && info.Candidate != null && info.AssetPath == job.CurrentAssetPath;
            return isCurrent ? $" / 候補 {info.Candidate}（{info.CandidateIndex} / 上限 {info.CandidateLimit}）" : string.Empty;
        }

        private bool CanAnalyze()
        {
            bool isEnvironmentReady = _environment != null && _environment.CanAnalyze;
            return isEnvironmentReady && !AnalysisJobRunner.IsRunning;
        }

        /// <summary>環境に問題があるときだけ、問題と「環境を再確認」ボタンを出す（問題が無ければ何も出さない）。</summary>
        private void DrawEnvironment()
        {
            if (_environment == null || _environment.CanAnalyze)
            {
                return;
            }

            foreach (string problem in _environment.Problems)
            {
                EditorGUILayout.HelpBox(problem, MessageType.Error);
            }

            if (GUILayout.Button("環境を再確認", GUILayout.Width(100f)))
            {
                OnRecheckClicked();
            }
        }

        private void DrawSettings()
        {
            // 圧縮 Quality の選択と Compare（全候補の評価）は当面出さず、常に Best の候補で通常の解析をする。
            // 実行中は基準を変えさせない（途中で基準が変わると、一覧の判定が混ざるため）。
            using (new EditorGUI.DisabledScope(AnalysisJobRunner.IsRunning))
            {
                int profileIndex = Math.Max(0, Array.IndexOf(ProfileKinds, _profile));
                int selected = EditorGUILayout.Popup("画質の基準", profileIndex, ProfileNames);
                if (selected != profileIndex)
                {
                    OnProfileChanged(ProfileKinds[selected]);
                }
            }

            using (new EditorGUI.DisabledScope(!CanAnalyze()))
            {
                if (GUILayout.Button("選択した素材を解析"))
                {
                    OnAnalyzeClicked();
                }
            }

            if (!string.IsNullOrEmpty(_message))
            {
                EditorGUILayout.HelpBox(_message, MessageType.Info);
            }

            foreach (string excluded in _excluded.Take(10))
            {
                EditorGUILayout.LabelField("除外: " + excluded, EditorStyles.miniLabel);
            }
        }

        /// <summary>キャッシュの件数・容量と、全削除のボタン（仕様第10.5節・第10.11節）。</summary>
        private void DrawCache()
        {
            EditorGUILayout.BeginHorizontal();
            string text = $"キャッシュ: {_cacheStatistics.FileCount} 件 / {_cacheStatistics.TotalBytes / BytesPerMiB:0.##} MiB";
            const string tooltip = "解析で測った値の保存先（プロジェクトの Library フォルダ）。画像は保存しない。"
                + "Library を消すとキャッシュも消え、次の解析で測り直す。";
            EditorGUILayout.LabelField(new GUIContent(text, tooltip), EditorStyles.miniLabel);
            bool canDelete = !AnalysisJobRunner.IsRunning && _cacheStatistics.FileCount > 0;
            using (new EditorGUI.DisabledScope(!canDelete))
            {
                if (GUILayout.Button("キャッシュをすべて削除", GUILayout.Width(150f)))
                {
                    OnDeleteCacheClicked();
                }
            }

            EditorGUILayout.EndHorizontal();
        }

        private void OnDeleteCacheClicked()
        {
            DeleteAllCache();
        }

        private void DeleteAllCache()
        {
            string message = $"保存済みの測定値 {_cacheStatistics.FileCount} 件（{_cacheStatistics.TotalBytes / BytesPerMiB:0.##} MiB）をすべて削除します。\n"
                + "次に解析するときは、すべて測り直します（時間がかかります）。表示中の一覧はそのまま残ります。";
            if (!EditorUtility.DisplayDialog("キャッシュをすべて削除", message, "削除する", "キャンセル"))
            {
                return;
            }

            if (AnalysisJobRunner.IsRunning)
            {
                _message = "解析中はキャッシュを削除できません。";
                _isJobMessage = false;
                return;
            }

            int deleted = new LocalCacheStore().DeleteAll();
            RefreshCacheStatistics();
            _message = $"キャッシュを {deleted} 件削除しました。";
            _isJobMessage = false;
        }

        private void RefreshCacheStatistics()
        {
            _cacheStatistics = new LocalCacheStore().GetStatistics();
        }

        private void OnProfileChanged(QualityProfileKind profile)
        {
            _profile = profile;
            RejudgeDisplayedResults();
        }

        /// <summary>
        /// 表示中の一覧を、新しい「画質の基準」で判定し直す（保存済みの測定値だけを使う。インポートなし）。
        /// 一覧が無ければ何もしない（次の解析から新しい基準を使う）。
        /// </summary>
        private void RejudgeDisplayedResults()
        {
            AnalysisJob shown = AnalysisJobRunner.Current;
            if (shown == null || shown.IsActive || shown.Targets.Count == 0)
            {
                return;
            }

            List<string> targets = new List<string>(shown.Targets);
            SearchSettings search = new SearchSettings { Mode = SearchMode.Best };
            bool isStarted = AnalysisJobRunner.TryStart(targets, search, QualityProfile.Create(_profile), AnalysisJobMode.Rejudge);
            int profileIndex = Math.Max(0, Array.IndexOf(ProfileKinds, _profile));
            _message = isStarted
                ? $"画質の基準を「{ProfileNames[profileIndex]}」に変えたので、表示中の {targets.Count} 件を判定し直しています（保存済みの測定値だけを使います）。"
                : "判定し直せません（Play Mode 中など）。";
            _isJobMessage = isStarted;
        }

        private void DrawSummary()
        {
            if (Results.Count == 0)
            {
                return;
            }

            int recommended = Results.Count(result => result.Status == OptimizationStatus.Recommend);
            long currentBytes = Results.Where(result => result.Status == OptimizationStatus.Recommend).Sum(result => result.CurrentBytes);
            long savedBytes = Results.Sum(result => result.SavedBytes);
            int notApplicable = Results.Count(result => result.Status == OptimizationStatus.NotApplicable);
            int review = Results.Count(result => result.Status == OptimizationStatus.ReviewRequired);
            int improve = Results.Count(result => result.Status == OptimizationStatus.ImproveQuality);
            int notAnalyzed = Results.Count(result => result.Status == OptimizationStatus.NotAnalyzed);
            long increasedBytes = Results.Sum(result => result.IncreasedBytes);
            string notAnalyzedText = notAnalyzed > 0 ? $" / 未解析 {notAnalyzed}" : string.Empty;
            EditorGUILayout.LabelField(
                $"解析 {Results.Count} 件 / 推奨 {recommended} / 画質改善 {improve} / 要確認 {review} / 対象外 {notApplicable}{notAnalyzedText} / "
                + $"テクスチャのメモリ削減（推定）: {savedBytes / BytesPerMiB:0.###} MiB（推奨対象の現行 {currentBytes / BytesPerMiB:0.###} MiB） / "
                + $"画質改善による容量の増加: +{increasedBytes / BytesPerMiB:0.###} MiB",
                EditorStyles.miniLabel);
        }

        private void DrawResults()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (OptimizationResult result in Results)
            {
                EditorGUILayout.BeginHorizontal();
                bool canCompare = result.Width > 0 && result.Status != OptimizationStatus.NotApplicable;
                using (new EditorGUI.DisabledScope(!canCompare))
                {
                    if (GUILayout.Button("比較", GUILayout.Width(44f)))
                    {
                        OnCompareClicked(result);
                    }
                }

                StatusBadge.DrawLayout(result.Status);
                string tooltip = DescribeWarnings(result);
                EditorGUILayout.LabelField(new GUIContent(DescribeRow(result), tooltip), EditorStyles.miniLabel);
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.EndScrollView();
        }

        /// <summary>行に乗せたときの注意（平易な文だけ。開発用の Diagnostics は出さない）。</summary>
        private static string DescribeWarnings(OptimizationResult result)
        {
            return result.Warnings.Count > 0 ? "注意:\n" + string.Join("\n", result.Warnings) : string.Empty;
        }

        private static string DescribeRow(OptimizationResult result)
        {
            string name = Path.GetFileName(result.AssetPath ?? result.Guid);
            string current = result.CurrentFormat ?? "-";
            string recommended = result.Recommended.HasValue ? result.Recommended.Value.Format.Name
                : result.ReferenceRecommendation.HasValue ? $"（参考 {result.ReferenceRecommendation.Value.Format.Name}）" : "-";
            string warnings = result.Warnings.Count > 0 ? $"（注意 {result.Warnings.Count} 件: マウスを乗せると表示）" : string.Empty;
            return $"{name} | {result.Usage} | 現行 {current} | 推奨 {recommended} | {DescribeSizeChange(result)} | {result.Reason}{warnings}";
        }

        /// <summary>容量の変化: 推奨は削減、画質改善は増加（同じ容量なら ±0%）。</summary>
        private static string DescribeSizeChange(OptimizationResult result)
        {
            switch (result.Status)
            {
                case OptimizationStatus.Recommend:
                    return $"削減 {result.SavedPercent:0.#}%";
                case OptimizationStatus.ImproveQuality:
                    return result.IncreasedBytes > 0 ? $"容量 +{result.IncreasedPercent:0.#}%" : "容量 ±0%";
                default:
                    return "削減 -";
            }
        }

        private void OnRecheckClicked()
        {
            _environment = AndroidEnvironmentValidator.Validate();

            // 問題が無いと表示が変わらず、押したことが分からないため、結果を必ず表示する。
            string time = DateTime.Now.ToString("HH:mm:ss");
            _message = _environment.CanAnalyze
                ? $"環境を再確認しました（{time}）: 問題ありません。Project ウィンドウで素材かフォルダを選択して「選択した素材を解析」を押してください。"
                : $"環境を再確認しました（{time}）: 問題が {_environment.Problems.Count} 件あります（上の赤い表示を参照）。";
            _isJobMessage = false;
        }

        private void OnAnalyzeClicked()
        {
            AnalyzeSelection();
        }

        private void OnCompareClicked(OptimizationResult result)
        {
            OpenComparison(result);
        }

        private void OnCancelClicked()
        {
            AnalysisJobRunner.RequestCancel();
        }

        private void OnResumeClicked()
        {
            ResumeJob();
        }

        /// <summary>選択した素材を対象に解析ジョブを始める（対象は開始時点で固定する）。</summary>
        private void AnalyzeSelection()
        {
            // 環境の表示を常時は出さないため、解析の直前に毎回確認する（問題があれば上部に赤い表示が出る）。
            _environment = AndroidEnvironmentValidator.Validate();
            if (!_environment.CanAnalyze)
            {
                _message = "環境に問題があるため解析できません（上の赤い表示を参照）。";
                _isJobMessage = false;
                return;
            }

            CollectedTargets targets = TextureSelectionCollector.FromSelection(Selection.assetGUIDs);
            _excluded = targets.Excluded;
            if (targets.Guids.Count == 0)
            {
                _message = "解析対象が 0 件です（Assets/ 配下のテクスチャまたはフォルダを Project ウィンドウで選択してください）。";
                _isJobMessage = false;
                return;
            }

            SearchSettings search = new SearchSettings { Mode = SearchMode.Best };
            bool isStarted = AnalysisJobRunner.TryStart(targets.Guids, search, QualityProfile.Create(_profile));
            _message = isStarted
                ? $"{targets.Guids.Count} 件の解析を始めました（設定は変更しません。解析中も Editor を操作できます）。"
                : "解析を始められません（実行中のジョブがある、または Play Mode 中）。";
            _isJobMessage = isStarted;
        }

        private void ResumeJob()
        {
            bool isResumed = AnalysisJobRunner.TryResume();
            _message = isResumed
                ? "前回の解析を再開しました（評価済みの候補は再利用します）。"
                : "再開できません（実行中のジョブがある、Play Mode 中、または再開できる状態がない）。";
            _isJobMessage = isResumed;
        }

        private static void OpenComparison(OptimizationResult result)
        {
            PreviewTarget current = new PreviewTarget(PreviewSource.Current);
            PreviewTarget reference = new PreviewTarget(PreviewSource.Reference);
            CompressionCandidate? candidate = result.Recommended ?? result.ReferenceRecommendation;
            if (result.Status == OptimizationStatus.ImproveQuality && candidate.HasValue)
            {
                // 画質改善は、今の設定が元画像との差の基準を満たさない素材。提案した形式を元画像とも現行とも比べられるよう 3 枚並べる。
                TextureComparisonWindow.Open(result, reference, current, new PreviewTarget(PreviewSource.Candidate, candidate.Value));
                return;
            }

            PreviewTarget second = candidate.HasValue ? new PreviewTarget(PreviewSource.Candidate, candidate.Value) : reference;
            TextureComparisonWindow.Open(result, current, second);
        }
    }
}
