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

        /// <summary>
        /// 今の選択から集めた解析対象（ボタンに件数を出すため）。選択・プロジェクトが変わったときだけ集め直す
        /// （描画のたびには集めない）。解析を始めるときは、同じ方法で集め直したものを使う。
        /// </summary>
        private CollectedTargets _selectionTargets = new CollectedTargets();

        /// <summary>_selectionTargets を集めたときの Selection.assetGUIDs（変わったかを比べるため）。</summary>
        private string[] _selectedGuids;

        /// <summary>解析中にプロジェクトが変わり、選択の対象を集め直す必要があるか（ジョブが終わったら集め直す）。</summary>
        private bool _isSelectionDirty;
        private string _message;

        /// <summary>_message が「解析を始めた・再開した」の知らせか（ジョブが終わったら消す）。</summary>
        private bool _isJobMessage;
        private Vector2 _scroll;

        /// <summary>キャッシュの件数と容量（開いたとき・ジョブが変わったとき・削除の後だけ数え直す）。</summary>
        private CacheStatistics _cacheStatistics;

        private const string ApplyRecordTooltip = "元に戻すための記録は、プロジェクトの Library フォルダに保存します。"
            + "Library を消すと、このツールからは元に戻せません（Git などで戻してください）。";

        private readonly TextureSettingsApplier _applier = new TextureSettingsApplier(new ApplyManifestStore());

        /// <summary>適用済みの素材（GUID → 適用した形式）。開いたとき・ジョブが変わったとき・適用・復元の後に読み直す。</summary>
        private readonly Dictionary<string, string> _applied = new Dictionary<string, string>();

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
            RefreshApplied();
            RefreshSelectionTargets();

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
            DrawApplyActions();
            DrawResults();
        }

        private void OnJobChanged()
        {
            if (!AnalysisJobRunner.IsRunning)
            {
                _lastState = AnalysisJobRunner.LoadLastState();
                ClearJobMessage();
                RefreshCacheStatistics();
                RefreshApplied();
                RefreshSelectionTargetsIfDirty();
            }

            Repaint();
        }

        private void OnSelectionChange()
        {
            RefreshSelectionTargets();
            Repaint();
        }

        /// <summary>
        /// 2 列表示の Project ウィンドウで左の列のフォルダをクリックすると、Selection.assetGUIDs は変わるが Selection.objects は変わらず、
        /// OnSelectionChange が呼ばれない。そのため、定期的な更新（1 秒に約 10 回）で assetGUIDs を前回と比べ、変わっていたら集め直す。
        /// </summary>
        private void OnInspectorUpdate()
        {
            RefreshSelectionTargetsIfSelectionChanged();
        }

        private void OnProjectChange()
        {
            // 解析中は一時素材のインポートのたびに呼ばれるので、集め直しはジョブが終わるまで待つ（解析中はボタンを押せない）。
            if (AnalysisJobRunner.IsRunning)
            {
                _isSelectionDirty = true;
                return;
            }

            RefreshSelectionTargets();
            Repaint();
        }

        private void RefreshSelectionTargets()
        {
            _selectedGuids = Selection.assetGUIDs;
            _selectionTargets = TextureSelectionCollector.FromSelection(_selectedGuids);
            _isSelectionDirty = false;
        }

        private void RefreshSelectionTargetsIfSelectionChanged()
        {
            string[] guids = Selection.assetGUIDs;
            if (_selectedGuids != null && guids.SequenceEqual(_selectedGuids))
            {
                return;
            }

            RefreshSelectionTargets();
            Repaint();
        }

        private void RefreshSelectionTargetsIfDirty()
        {
            if (_isSelectionDirty)
            {
                RefreshSelectionTargets();
            }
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
            string usage = job.CurrentUsage.HasValue && job.CurrentUsage.Value != TextureUsage.NotApplicable ? ComparisonLabels.GetUsageName(job.CurrentUsage.Value) : "判定前";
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

            DrawAnalyzeButton();

            if (!string.IsNullOrEmpty(_message))
            {
                EditorGUILayout.HelpBox(_message, MessageType.Info);
            }

            foreach (string excluded in _excluded.Take(10))
            {
                EditorGUILayout.LabelField("除外: " + excluded, EditorStyles.miniLabel);
            }
        }

        /// <summary>
        /// 「選択した素材を解析」のボタン。押す前に、今の選択で解析の対象になる Texture2D の数と、除外する項目の数を出す。
        /// 対象が 0 件のときは押せないようにし、選び方を下に出す。
        /// </summary>
        private void DrawAnalyzeButton()
        {
            int targetCount = _selectionTargets.Guids.Count;
            int excludedCount = _selectionTargets.Excluded.Count;
            EditorGUILayout.BeginHorizontal();
            bool canPress = CanAnalyze() && targetCount > 0;
            using (new EditorGUI.DisabledScope(!canPress))
            {
                const string tooltip = "Project ウィンドウで選択しているテクスチャと、選択しているフォルダの下にあるテクスチャを解析します。";
                if (GUILayout.Button(new GUIContent($"選択した素材を解析（{targetCount} 件）", tooltip)))
                {
                    OnAnalyzeClicked();
                }
            }

            if (excludedCount > 0)
            {
                string list = string.Join("\n", _selectionTargets.Excluded.Take(10));
                string more = excludedCount > 10 ? $"\nほか {excludedCount - 10} 件" : string.Empty;
                EditorGUILayout.LabelField(new GUIContent($"除外 {excludedCount} 件", list + more), EditorStyles.miniLabel, GUILayout.Width(80f));
            }

            EditorGUILayout.EndHorizontal();

            if (targetCount == 0)
            {
                EditorGUILayout.LabelField("Project ウィンドウで、Assets/ 配下のテクスチャかフォルダを選択すると解析できます。", EditorStyles.miniLabel);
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
            bool canModify = TextureSettingsApplier.CanModifyNow(out _);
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
                DrawRowAction(result, canModify);
                string tooltip = DescribeWarnings(result);
                string applied = _applied.TryGetValue(result.Guid, out string appliedFormat) ? $"【適用済み: {appliedFormat}】" : string.Empty;
                EditorGUILayout.LabelField(new GUIContent(applied + DescribeRow(result), tooltip), EditorStyles.miniLabel);
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.EndScrollView();
        }

        /// <summary>行に乗せたときの注意（平易な文だけ。開発用の Diagnostics は出さない）。</summary>
        private static string DescribeWarnings(OptimizationResult result)
        {
            return result.Warnings.Count > 0 ? "注意:\n" + string.Join("\n", result.Warnings) : string.Empty;
        }

        /// <summary>「推奨をまとめて適用」「適用したものをすべて元に戻す」（どちらも確認ダイアログ付き）。</summary>
        private void DrawApplyActions()
        {
            if (Results.Count == 0 && _applied.Count == 0)
            {
                return;
            }

            List<OptimizationResult> targets = GetBulkApplyTargets();
            long saving = targets.Sum(result => result.SavedBytes);
            bool canModify = TextureSettingsApplier.CanModifyNow(out string busy);
            string disabledNote = canModify ? string.Empty : "\n" + busy;
            EditorGUILayout.BeginHorizontal();
            using (new EditorGUI.DisabledScope(!canModify || targets.Count == 0))
            {
                string label = $"推奨をまとめて適用（{targets.Count} 件・{saving / BytesPerMiB:0.##} MiB 削減）";
                if (GUILayout.Button(new GUIContent(label, ApplyRecordTooltip + disabledNote)))
                {
                    OnApplyAllClicked();
                }
            }

            using (new EditorGUI.DisabledScope(!canModify || _applied.Count == 0))
            {
                if (GUILayout.Button(new GUIContent($"適用したものをすべて元に戻す（{_applied.Count} 件）", ApplyRecordTooltip + disabledNote)))
                {
                    OnRestoreAllClicked();
                }
            }

            EditorGUILayout.EndHorizontal();
        }

        /// <summary>行ごとの「適用」（推奨・画質改善）または「元に戻す」（適用済み）。</summary>
        private void DrawRowAction(OptimizationResult result, bool canModify)
        {
            bool isApplied = _applied.ContainsKey(result.Guid);
            using (new EditorGUI.DisabledScope(!canModify))
            {
                if (isApplied)
                {
                    if (GUILayout.Button(new GUIContent("元に戻す", ApplyRecordTooltip), GUILayout.Width(64f)))
                    {
                        OnRestoreClicked(result.Guid);
                    }

                    return;
                }

                using (new EditorGUI.DisabledScope(!TextureSettingsApplier.IsApplicable(result, true)))
                {
                    if (GUILayout.Button(new GUIContent("適用", ApplyRecordTooltip), GUILayout.Width(64f)))
                    {
                        OnApplyClicked(result);
                    }
                }
            }
        }

        /// <summary>まとめて適用する対象: 「推奨」（容量が減る）で、まだ適用していないもの。画質改善は個別の操作だけ。</summary>
        private List<OptimizationResult> GetBulkApplyTargets()
        {
            return Results.Where(result => TextureSettingsApplier.IsApplicable(result, false) && !_applied.ContainsKey(result.Guid)).ToList();
        }

        private void RefreshApplied()
        {
            _applied.Clear();
            foreach (string guid in _applier.Store.GetGuids())
            {
                if (_applier.Store.TryLoad(guid, out ApplyManifest manifest))
                {
                    _applied[guid] = manifest.appliedFormat;
                }
            }
        }

        // 適用・復元は再インポートを伴うため、描画の途中ではなく描画の後に行う。
        private void OnApplyClicked(OptimizationResult result)
        {
            EditorApplication.delayCall += () => ApplyOne(result);
        }

        private void OnRestoreClicked(string guid)
        {
            EditorApplication.delayCall += () => RestoreOne(guid);
        }

        private void OnApplyAllClicked()
        {
            EditorApplication.delayCall += ApplyAll;
        }

        private void OnRestoreAllClicked()
        {
            EditorApplication.delayCall += RestoreAll;
        }

        private void ApplyOne(OptimizationResult result)
        {
            if (result.Status == OptimizationStatus.ImproveQuality)
            {
                string name = Path.GetFileName(result.AssetPath);
                string message = $"{name} を {result.Recommended?.Format.Name}（画質優先）に変更します。\n"
                    + $"画質は上がりますが、テクスチャのメモリが {result.IncreasedPercent:0.#}%（{result.IncreasedBytes / BytesPerMiB:0.##} MiB）増えます。\n\n"
                    + ApplyRecordTooltip;
                if (!EditorUtility.DisplayDialog("画質改善を適用", message, "適用する", "キャンセル"))
                {
                    return;
                }
            }

            ApplyReport report = _applier.Apply(result, true);
            FinishOperation(new List<ApplyReport> { report });
        }

        private void RestoreOne(string guid)
        {
            ApplyReport report = _applier.Restore(guid, false);
            if (report.Outcome == ApplyOutcome.Conflict)
            {
                string message = $"{Path.GetFileName(report.AssetPath)}: {report.Message}\n\n元に戻しますか？";
                if (EditorUtility.DisplayDialog("元に戻す", message, "元に戻す", "キャンセル"))
                {
                    report = _applier.Restore(guid, true);
                }
            }

            FinishOperation(new List<ApplyReport> { report });
        }

        private void ApplyAll()
        {
            List<OptimizationResult> targets = GetBulkApplyTargets();
            if (targets.Count == 0)
            {
                return;
            }

            long saving = targets.Sum(result => result.SavedBytes);
            string message = $"推奨が出た {targets.Count} 件に、推奨の形式（画質優先）を適用します。\n"
                + $"テクスチャのメモリが約 {saving / BytesPerMiB:0.##} MiB 減ります（推定）。\n\n"
                + "「画質改善」の素材は含みません（行の「適用」から個別に適用できます）。" + "\n" + ApplyRecordTooltip;
            if (!EditorUtility.DisplayDialog("推奨をまとめて適用", message, "適用する", "キャンセル"))
            {
                return;
            }

            RunBatch(targets.Count, "適用中", index => (Path.GetFileName(targets[index].AssetPath), () => _applier.Apply(targets[index], false)));
        }

        private void RestoreAll()
        {
            List<string> guids = _applied.Keys.ToList();
            if (guids.Count == 0)
            {
                return;
            }

            string message = $"適用した {guids.Count} 件を、適用前の設定に戻します。\n"
                + "適用の後に Import 設定を手で変えた素材は戻さずに残します（行の「元に戻す」から個別に戻せます）。";
            if (!EditorUtility.DisplayDialog("適用したものをすべて元に戻す", message, "元に戻す", "キャンセル"))
            {
                return;
            }

            RunBatch(guids.Count, "元に戻しています", index => (guids[index], () => _applier.Restore(guids[index], false)));
        }

        /// <summary>まとめて実行する（中断できる進捗バー付き。中断しても、処理済みの分は記録が残り、個別に戻せる）。</summary>
        private void RunBatch(int count, string action, Func<int, (string Name, Func<ApplyReport> Run)> getItem)
        {
            List<ApplyReport> reports = new List<ApplyReport>();
            bool isCancelled = false;
            try
            {
                for (int i = 0; i < count; i++)
                {
                    (string name, Func<ApplyReport> run) = getItem(i);
                    if (EditorUtility.DisplayCancelableProgressBar("ASTC Texture Optimizer", $"{action} {i + 1} / {count}: {name}", (float)i / count))
                    {
                        isCancelled = true;
                        break;
                    }

                    reports.Add(run());
                }
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            FinishOperation(reports, isCancelled ? count - reports.Count : 0);
        }

        /// <summary>適用・復元の結果を件数と理由でまとめて表示し、適用済みの一覧を読み直す。</summary>
        private void FinishOperation(List<ApplyReport> reports, int cancelledCount = 0)
        {
            RefreshApplied();
            int applied = reports.Count(report => report.Outcome == ApplyOutcome.Applied);
            int restored = reports.Count(report => report.Outcome == ApplyOutcome.Restored);
            List<string> parts = new List<string>();
            if (applied > 0)
            {
                parts.Add($"適用 {applied} 件");
            }

            if (restored > 0)
            {
                parts.Add($"元に戻した {restored} 件");
            }

            foreach (ApplyOutcome outcome in new[] { ApplyOutcome.Skipped, ApplyOutcome.Conflict, ApplyOutcome.Failed })
            {
                int count = reports.Count(report => report.Outcome == outcome);
                if (count > 0)
                {
                    parts.Add($"{DescribeOutcome(outcome)} {count} 件");
                }
            }

            if (cancelledCount > 0)
            {
                parts.Add($"中断のため未処理 {cancelledCount} 件");
            }

            IEnumerable<string> details = reports
                .Where(report => report.Outcome != ApplyOutcome.Applied && report.Outcome != ApplyOutcome.Restored)
                .Take(5)
                .Select(report => $"・{Path.GetFileName(report.AssetPath ?? report.Guid)}: {report.Message}");
            string single = reports.Count == 1 && (applied + restored) == 1 ? $"\n{Path.GetFileName(reports[0].AssetPath)}: {reports[0].Message}" : string.Empty;
            _message = string.Join(" / ", parts) + single + string.Concat(details.Select(line => "\n" + line));
            _isJobMessage = false;
            Repaint();
        }

        private static string DescribeOutcome(ApplyOutcome outcome)
        {
            switch (outcome)
            {
                case ApplyOutcome.Skipped:
                    return "対象外";
                case ApplyOutcome.Conflict:
                    return "手で変更済みのため戻さなかった";
                default:
                    return "失敗";
            }
        }

        private static string DescribeRow(OptimizationResult result)
        {
            string name = Path.GetFileName(result.AssetPath ?? result.Guid);
            string current = result.CurrentFormat ?? "-";
            string recommended = result.Recommended.HasValue ? result.Recommended.Value.Format.Name
                : result.ReferenceRecommendation.HasValue ? $"（参考 {result.ReferenceRecommendation.Value.Format.Name}）" : "-";
            string warnings = result.Warnings.Count > 0 ? $"（注意 {result.Warnings.Count} 件: マウスを乗せると表示）" : string.Empty;
            return $"{name} | {ComparisonLabels.GetUsageName(result.Usage)} | 現行 {current} | 推奨 {recommended} | {DescribeSizeChange(result)} | {result.Reason}{warnings}";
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

            // ボタンに出した件数と同じ方法で集め直す（選択の変更の知らせが届く前に押された場合にも、今の選択を使う）。
            RefreshSelectionTargets();
            CollectedTargets targets = _selectionTargets;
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
                ? $"{targets.Guids.Count} 件の解析を始めました（設定は変更しません）。"
                    + "解析中は Unity のインポートが続くため、Editor はほとんど操作できません。"
                    + "途中で止めるときは Cancel を押してください（評価済みの結果は残り、Resume で続きから再開できます）。"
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
