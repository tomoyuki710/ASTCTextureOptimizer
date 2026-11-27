using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// Optimizer ウィンドウ（Phase 3a の最小版）。Project ウィンドウで選択した素材だけを解析し、結果と比較ビューを表示する。
    /// ウィンドウを開いただけでは解析・インポートしない。結果はメモリ内のみ（永続キャッシュは Phase 3b）。
    /// </summary>
    public sealed class AstcOptimizerWindow : EditorWindow
    {
        private const double BytesPerMiB = 1048576.0;

        private readonly List<OptimizationResult> _results = new List<OptimizationResult>();
        private AndroidEnvironmentReport _environment;
        private SearchMode _mode = SearchMode.Best;
        private bool _isCompare;
        private List<string> _excluded = new List<string>();
        private string _message;
        private Vector2 _scroll;

        [MenuItem("Tools/ASTC Texture Optimizer")]
        private static void InspectorOpen()
        {
            GetWindow<AstcOptimizerWindow>(false, "ASTC Optimizer", true);
        }

        private void OnEnable()
        {
            // 設定の読み取りだけ（圧縮・インポートはしない）。
            _environment = AndroidEnvironmentValidator.Validate();
        }

        private void OnGUI()
        {
            EditorGUILayout.LabelField("ASTC Texture Optimizer", EditorStyles.boldLabel);
            EditorGUILayout.LabelField("対象: Selected Assets（Assets/ only。Packages/・Library/ は対象外）");
            DrawEnvironment();
            DrawSettings();
            DrawSummary();
            DrawResults();
        }

        private void DrawEnvironment()
        {
            if (_environment == null)
            {
                return;
            }

            string profile = _environment.ActiveBuildProfileName ?? "プラットフォーム既定";
            EditorGUILayout.LabelField($"Platform: Android 固定 / Active: {_environment.ActiveBuildTarget} / Subtarget: {_environment.AndroidSubtarget} / Build Profile: {profile}", EditorStyles.miniLabel);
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
            EditorGUILayout.BeginHorizontal();
            _mode = (SearchMode)EditorGUILayout.EnumPopup("Quality", _mode);
            _isCompare = EditorGUILayout.ToggleLeft("Compare（全候補を評価・推奨しない）", _isCompare);
            EditorGUILayout.EndHorizontal();
            EditorGUILayout.LabelField("Quality Profile: Strict（暫定値。仕様第6.7節）", EditorStyles.miniLabel);

            using (new EditorGUI.DisabledScope(_environment == null || !_environment.CanAnalyze))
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

        private void DrawSummary()
        {
            if (_results.Count == 0)
            {
                return;
            }

            int recommended = _results.Count(result => result.Status == OptimizationStatus.Recommend);
            long currentBytes = _results.Where(result => result.Status == OptimizationStatus.Recommend).Sum(result => result.CurrentBytes);
            long savedBytes = _results.Sum(result => result.SavedBytes);
            int notApplicable = _results.Count(result => result.Status == OptimizationStatus.NotApplicable);
            int review = _results.Count(result => result.Status == OptimizationStatus.ReviewRequired);
            EditorGUILayout.LabelField(
                $"解析 {_results.Count} 件 / 推奨 {recommended} / 要確認 {review} / 対象外 {notApplicable} / "
                + $"推定 GPU テクスチャペイロード（全 mip 常駐時）の削減: {savedBytes / BytesPerMiB:0.###} MiB（推奨対象の現行 {currentBytes / BytesPerMiB:0.###} MiB）",
                EditorStyles.miniLabel);
        }

        private void DrawResults()
        {
            _scroll = EditorGUILayout.BeginScrollView(_scroll);
            foreach (OptimizationResult result in _results)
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

                string tooltip = string.Join("\n", result.Warnings);
                EditorGUILayout.LabelField(new GUIContent(DescribeRow(result), tooltip), EditorStyles.miniLabel);
                EditorGUILayout.EndHorizontal();
            }

            EditorGUILayout.EndScrollView();
        }

        private static string DescribeRow(OptimizationResult result)
        {
            string name = Path.GetFileName(result.AssetPath ?? result.Guid);
            string current = result.CurrentFormat != null ? $"{result.CurrentFormat}/{result.CurrentQuality}" : "-";
            string recommended = result.Recommended.HasValue ? result.Recommended.Value.Name
                : result.ReferenceRecommendation.HasValue ? $"（参考 {result.ReferenceRecommendation.Value.Name}）" : "-";
            string saved = result.Status == OptimizationStatus.Recommend ? $"{result.SavedPercent:0.#}%" : "-";
            string warnings = result.Warnings.Count > 0 ? $" ⚠{result.Warnings.Count}" : string.Empty;
            return $"{name} | {result.Usage} | {result.Status} | 現行 {current} | 推奨 {recommended} | 削減 {saved} | {result.Reason}{warnings}";
        }

        private void OnRecheckClicked()
        {
            _environment = AndroidEnvironmentValidator.Validate();
        }

        private void OnAnalyzeClicked()
        {
            AnalyzeSelection();
        }

        private void OnCompareClicked(OptimizationResult result)
        {
            OpenComparison(result);
        }

        private void AnalyzeSelection()
        {
            CollectedTargets targets = TextureSelectionCollector.FromSelection(Selection.assetGUIDs);
            _excluded = targets.Excluded;
            _results.Clear();
            if (targets.Guids.Count == 0)
            {
                _message = "解析対象が 0 件です（Assets/ 配下のテクスチャまたはフォルダを Project ウィンドウで選択してください）。";
                return;
            }

            using (CancellationTokenSource cancellation = new CancellationTokenSource())
            {
                try
                {
                    LocalCacheStore cache = new LocalCacheStore();
                    for (int i = 0; i < targets.Guids.Count; i++)
                    {
                        int index = i;
                        TextureAnalysisSettings settings = new TextureAnalysisSettings { Cache = cache };
                        settings.Search.Mode = _mode;
                        settings.Search.CompareAll = _isCompare;
                        settings.Progress = info => ShowProgress(info, index, targets.Guids.Count, cancellation);
                        _results.Add(TextureAnalyzer.Analyze(targets.Guids[i], settings, cancellation.Token));
                        if (cancellation.IsCancellationRequested)
                        {
                            break;
                        }
                    }
                }
                finally
                {
                    EditorUtility.ClearProgressBar();
                }

                _message = cancellation.IsCancellationRequested
                    ? $"キャンセルしました（{_results.Count} / {targets.Guids.Count} 件まで処理、最後の 1 件は中断）。"
                    : $"{_results.Count} 件を解析しました（設定は変更していません）。";
            }
        }

        /// <summary>
        /// 同期インポートの前に処理内容を表示する。キャンセルは次の候補の境界で反映される（インポート中は即時中断できない）。
        /// </summary>
        private static void ShowProgress(AnalysisProgressInfo info, int textureIndex, int textureCount, CancellationTokenSource cancellation)
        {
            float candidateProgress = info.CandidateLimit > 0 ? (float)info.CandidateIndex / info.CandidateLimit : 0f;
            float progress = (textureIndex + Mathf.Clamp01(candidateProgress)) / textureCount;
            string candidate = info.Candidate != null ? $" {info.Candidate}（{info.CandidateIndex} / 上限 {info.CandidateLimit}）" : string.Empty;
            string text = $"{textureIndex + 1} / {textureCount}: {info.AssetPath}\n{info.Stage}{candidate}";
            if (EditorUtility.DisplayCancelableProgressBar("ASTC Texture Optimizer: 解析中", text, progress))
            {
                cancellation.Cancel();
            }
        }

        private static void OpenComparison(OptimizationResult result)
        {
            PreviewTarget first = new PreviewTarget(PreviewSource.Current);
            CompressionCandidate? candidate = result.Recommended ?? result.ReferenceRecommendation;
            PreviewTarget second = candidate.HasValue
                ? new PreviewTarget(PreviewSource.Candidate, candidate.Value)
                : new PreviewTarget(PreviewSource.Reference);
            TextureComparisonWindow.Open(result, first, second);
        }
    }
}
