using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using UnityEditor;
using UnityEditor.Build;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// フル解像度・原寸比較ウィンドウ（仕様第9.2節）。Optimizer ウィンドウから明示操作で開く。
    /// A・B の 2 枚、または C を加えた 3 枚を並べる（拡大・移動は全ペインで連動）。
    /// 画像の生成は「開く」「対象の変更」のときだけ行い、パン・ズーム・切替・表示設定の変更では行わない。
    /// </summary>
    public sealed class TextureComparisonWindow : EditorWindow
    {
        // 倍率ボタンは原寸（100%）だけ。それ以上の拡大はマウスホイールで行う。
        private static readonly float[] ZoomButtons = { 1f };

        private static readonly string[] PaneLetters = { "A", "B", "C" };

        private const float SelectorLabelWidth = 16f;

        private const double BytesPerMiB = 1048576.0;

        /// <summary>「評価する」ボタンの幅（日本語のときの幅。英語の文言が長ければ広げる）。</summary>
        private const float EvaluateButtonWidth = 80f;

        private static string HeatmapLabel => Loc.T(
            "差分（A との違い。黒=同じ → 青 → 緑 → 黄 → 赤=大きく違う）",
            "Diff (difference from A. black = same → blue → green → yellow → red = very different)");

        private readonly TextureComparisonView _view = new TextureComparisonView();

        private OptimizationResult _result;
        private NormalMapEncoding _normalEncoding = NormalMapEncoding.DXT5nm;
        private TexturePreviewProvider _provider;
        private List<PreviewTarget> _targets = new List<PreviewTarget>();

        /// <summary>ペインごとの対象（<see cref="_targets"/> の番号）。2 枚または 3 枚。</summary>
        private List<int> _paneIndices = new List<int>();

        private PreviewImage[] _images = Array.Empty<PreviewImage>();
        private TextureComparisonViewportState _state = new TextureComparisonViewportState();

        private PreviewTexture[] _textures = Array.Empty<PreviewTexture>();
        private string _displayKey;

        // 差分ヒートマップ（2 枚目以降のペインごとに、A との違い。A・そのペイン・mip が同じ間は使い回す）。
        private PreviewTexture[] _heatmaps = Array.Empty<PreviewTexture>();
        private string[] _heatmapKeys = Array.Empty<string>();

        // 画面に残る文言なので、言語を切り替えたらすぐ新しい言語で見えるよう LocText で持つ。
        private LocText _error;

        /// <summary>適用・元に戻すの結果の知らせ（成功・飛ばした理由など）。言語を切り替えても追従するよう LocText で持つ。</summary>
        private LocText _notice;

        /// <summary>この素材に、このツールが最後に適用した形式と品質（適用していなければ null）。適用の記録から読む。</summary>
        private string _appliedFormat;
        private int _appliedQuality;

        private readonly TextureSettingsApplier _applier = new TextureSettingsApplier(new ApplyManifestStore());

        /// <summary>「最も劣化した場所へ」が未評価で使えなかった形式（「評価する」ボタンで評価する）。無ければ null。</summary>
        private CompressionCandidate? _pendingEvaluation;

        /// <summary>
        /// 「最も劣化した場所へ」で示す範囲（画像座標）。対象を変えたとき、Fit・100% を押したときに消す
        /// （ドラッグやホイールでの移動・拡大縮小では残す）。
        /// </summary>
        private RectInt? _highlightTile;

        /// <param name="third">3 枚目（C）。null なら 2 枚で開く。</param>
        public static void Open(OptimizationResult result, PreviewTarget first, PreviewTarget second, PreviewTarget? third = null)
        {
            TextureComparisonWindow window = GetWindow<TextureComparisonWindow>(false, WindowTitle, true);
            window.minSize = new Vector2(480f, 320f);
            window.SetResult(result, first, second, third);
        }

        private int PaneCount => _paneIndices.Count;

        private static string WindowTitle => Loc.T("ASTC 比較", "ASTC Compare");

        private void OnEnable()
        {
            titleContent = new GUIContent(WindowTitle);
            Loc.Changed += OnLanguageChanged;
            TextureSettingsApplier.Changed += OnApplyChanged;
        }

        private void OnDisable()
        {
            Loc.Changed -= OnLanguageChanged;
            TextureSettingsApplier.Changed -= OnApplyChanged;
            ReleaseAll();
        }

        /// <summary>どこかで適用・元に戻すが行われた（解析ウィンドウからの操作を含む）。この素材なら、適用済みの表示を読み直す。</summary>
        private void OnApplyChanged(string guid)
        {
            if (_result != null && guid == _result.Guid)
            {
                RefreshAppliedState();
                Repaint();
            }
        }

        private void RefreshAppliedState()
        {
            _appliedFormat = null;
            _appliedQuality = 0;
            if (_result == null || !_applier.Store.TryLoad(_result.Guid, out ApplyManifest manifest))
            {
                return;
            }

            if (!string.IsNullOrEmpty(manifest.appliedFormat))
            {
                _appliedFormat = manifest.appliedFormat;
                _appliedQuality = manifest.appliedQuality;
            }
        }

        private void OnLanguageChanged()
        {
            titleContent = new GUIContent(WindowTitle);
            Repaint();
        }

        private void SetResult(OptimizationResult result, PreviewTarget first, PreviewTarget second, PreviewTarget? third)
        {
            ReleaseAll();
            _result = result;
            _provider = new TexturePreviewProvider(result.Guid);
            _targets = ComparisonLabels.GetTargets(result.IsCurrentHdrFormat);
            _paneIndices = new List<int> { IndexOf(first), IndexOf(second) };
            if (third.HasValue)
            {
                _paneIndices.Add(IndexOf(third.Value));
            }

            _state = new TextureComparisonViewportState();
            _state.SetFit(result.Width * result.FaceCount, result.Height);

            // 法線マップは、格納値（DXT5nm では X が A に入る）より復号した法線のほうが見比べやすいので、法線の表示で開く。
            if (result.Usage == TextureUsage.NormalMap)
            {
                _state.Channel = PreviewChannel.Normal;
            }

            _state.Exposure = GetInitialExposure();
            _normalEncoding = PlayerSettings.GetNormalMapEncoding(NamedBuildTarget.Android);
            _notice = null;
            RefreshAppliedState();
            LoadSelected();
        }

        private int IndexOf(PreviewTarget target)
        {
            return Math.Max(0, _targets.IndexOf(target));
        }

        private void OnGUI()
        {
            if (_result == null || _provider == null)
            {
                EditorGUILayout.HelpBox(
                    Loc.T(
                        "比較する結果がありません。Tools/ASTC Texture Optimizer から解析し、「比較」を押してください（Editor の再読込後は結果が破棄されます）。",
                        "No result to compare. Analyze from Tools/ASTC Texture Optimizer and click \"Compare\" (results are discarded when the Editor reloads)."),
                    MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField(_result.AssetPath, EditorStyles.boldLabel);
            DrawTargetSelector();
            DrawDisplayToolbar();
            DrawError();
            DrawLabels();

            // 情報行は描画後のペイン寸法で計算するため、位置だけ先に確保して描画後に書く。
            Rect infoRect = EditorGUILayout.GetControlRect();
            Rect area = GUILayoutUtility.GetRect(10f, 10000f, 10f, 10000f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            EnsureDisplayTextures();
            int mipWidth = (AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel) * _result.FaceCount);
            int mipHeight = AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel);
            bool isChanged = _view.Draw(area, GetShownTextures(), GetPaneLabels(), mipWidth, mipHeight, _state, _highlightTile);
            EditorGUI.LabelField(infoRect, BuildInfoText(), EditorStyles.miniLabel);
            if (isChanged)
            {
                Repaint();
            }
        }

        /// <summary>A・B・C の選択欄。C は「（なし）」を選ぶと 2 枚、対象を選ぶと 3 枚になる。</summary>
        private void DrawTargetSelector()
        {
            string[] names = _targets.Select(target => ComparisonLabels.GetOptionName(target, _result)).ToArray();
            string[] thirdNames = new[] { Loc.T("（なし）", "(none)") }.Concat(names).ToArray();
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = SelectorLabelWidth;
            EditorGUILayout.BeginHorizontal();
            int first = EditorGUILayout.Popup("A", _paneIndices[0], names);
            int second = EditorGUILayout.Popup("B", _paneIndices[1], names);
            int thirdOption = EditorGUILayout.Popup("C", PaneCount > 2 ? _paneIndices[2] + 1 : 0, thirdNames);
            EditorGUILayout.EndHorizontal();
            EditorGUIUtility.labelWidth = labelWidth;

            List<int> selected = new List<int> { first, second };
            if (thirdOption > 0)
            {
                selected.Add(thirdOption - 1);
            }

            if (!selected.SequenceEqual(_paneIndices))
            {
                OnTargetChanged(selected);
            }
        }

        private void DrawDisplayToolbar()
        {
            // mip の選択は当面出さず、常に mip 0（原寸）を表示する（判定も mip 0 だけ）。
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            if (GUILayout.Button("Fit", EditorStyles.toolbarButton))
            {
                OnFitClicked();
            }

            foreach (float zoom in ZoomButtons)
            {
                if (GUILayout.Button($"{zoom * 100f:0}%", EditorStyles.toolbarButton))
                {
                    OnZoomClicked(zoom);
                }
            }

            _state.Channel = (PreviewChannel)EditorGUILayout.EnumPopup(_state.Channel, EditorStyles.toolbarPopup, GUILayout.Width(70f));
            DrawBackgroundPopup();
            _state.Layout = (PreviewLayout)EditorGUILayout.EnumPopup(_state.Layout, EditorStyles.toolbarPopup, GUILayout.Width(85f));
            DrawExposurePopup();
            if (GUILayout.Button(Loc.T("切替 (Space)", "Toggle (Space)"), EditorStyles.toolbarButton))
            {
                OnToggleClicked();
            }

            _state.IsHeatmapVisible = GUILayout.Toggle(_state.IsHeatmapVisible, Loc.T("差分", "Diff"), EditorStyles.toolbarButton);
            // 対象は「最後の、参照（元画像）ではない画像」。元画像には劣化した場所がないので、対象にしない。
            int worstPane = GetWorstTargetPane();
            string last = PaneLetters[Math.Max(0, worstPane)];
            GUIContent worstButton = new GUIContent(
                Loc.T($"{last} の最も劣化した場所へ", $"Go to {last}'s worst area"),
                Loc.T(
                    $"{last} の画像で元画像との差が最も大きい場所を拡大し、枠で示す",
                    $"Zoom in on the area where {last} differs most from the original image, and outline it"));
            bool isWorstAvailable = worstPane >= 0;
            using (new EditorGUI.DisabledScope(!isWorstAvailable))
            {
                isWorstAvailable = GUILayout.Button(worstButton, EditorStyles.toolbarButton) && isWorstAvailable;
            }

            if (isWorstAvailable)
            {
                OnWorstTileClicked();
            }

            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        /// <summary>
        /// アルファの背景の選択欄。背景を使うのはアルファ付きの色だけなので、それ以外は選べなくする
        /// （欄は消さずに残し、ツールバーの並びを変えない）。
        /// </summary>
        private void DrawBackgroundPopup()
        {
            bool usesBackground = _result != null && PreviewTextureBuilder.UsesBackground(_result.Usage);
            string tooltip = usesBackground
                ? Loc.T("透明な部分の後ろに表示する背景", "Background shown behind transparent areas")
                : Loc.T(
                    "この素材のアルファは透明さを表さないので、背景は使いません（アルファ付きの色のときだけ選べます）",
                    "This texture's alpha does not represent transparency, so no background is used (available only for Color (with alpha))");
            using (new EditorGUI.DisabledScope(!usesBackground))
            {
                Rect rect = GUILayoutUtility.GetRect(new GUIContent(_state.Background.ToString()), EditorStyles.toolbarPopup, GUILayout.Width(70f));
                _state.Background = (PreviewBackground)EditorGUI.EnumPopup(rect, GUIContent.none, _state.Background, EditorStyles.toolbarPopup);
                GUI.Label(rect, new GUIContent(string.Empty, tooltip));
            }
        }

        /// <summary>エラーの表示。未評価の形式で「最も劣化した場所へ」が使えなかったときは、右に「評価する」ボタンを出す。</summary>
        private void DrawError()
        {
            if (!string.IsNullOrEmpty(_notice))
            {
                EditorGUILayout.HelpBox(_notice, MessageType.Info);
            }

            if (string.IsNullOrEmpty(_error))
            {
                return;
            }

            if (!_pendingEvaluation.HasValue)
            {
                EditorGUILayout.HelpBox(_error, MessageType.Error);
                return;
            }

            EditorGUILayout.BeginHorizontal();
            EditorGUILayout.HelpBox(_error, MessageType.Info);
            using (new EditorGUI.DisabledScope(AnalysisJobRunner.IsRunning))
            {
                GUIContent button = new GUIContent(
                    Loc.T("評価する", "Evaluate"),
                    Loc.T(
                        "この形式を測って合否を判定する（数秒。キャッシュに保存するので次からは一瞬）",
                        "Measure this format and judge pass/fail (a few seconds. Saved to the cache, so it is instant next time)"));

                // 文言がボタンより長い言語でも切れないよう、文言の幅が足りなければ広げる（日本語は今の 80px のまま）。
                float width = Mathf.Max(EvaluateButtonWidth, GUI.skin.button.CalcSize(new GUIContent(button.text)).x);
                if (GUILayout.Button(button, GUILayout.Width(width), GUILayout.Height(38f)))
                {
                    OnEvaluateClicked();
                }
            }

            EditorGUILayout.EndHorizontal();
        }

        /// <summary>ペインごとの情報の行。右端に、そのペインの形式の「適用」または「元に戻す」を置く。</summary>
        private void DrawLabels()
        {
            for (int i = 0; i < PaneCount; i++)
            {
                PreviewTarget target = _targets[_paneIndices[i]];
                PreviewImage image = i < _images.Length ? _images[i] : null;
                string description = ComparisonLabels.Describe(target, image, _result, _state.MipLevel);
                EditorGUILayout.BeginHorizontal();
                EditorGUILayout.LabelField($"{PaneLetters[i]}: {description}", EditorStyles.miniLabel);
                DrawPaneAction(target);
                EditorGUILayout.EndHorizontal();
            }
        }

        /// <summary>
        /// ペインの操作のボタン。
        /// 参照（非圧縮）: なし。適用済みの形式: 「適用済み」と「元に戻す」。今の設定と同じ形式: なし。それ以外の候補: 「適用」。
        /// 現行: 解析し直した後で、今の設定が適用済みの形式なら「元に戻す」。
        /// </summary>
        private void DrawPaneAction(PreviewTarget target)
        {
            PaneAction action = GetPaneAction(target);
            if (action == PaneAction.None)
            {
                return;
            }

            bool canModify = TextureSettingsApplier.CanModifyNow(out string busy);
            if (action == PaneAction.Revert)
            {
                // 同じ行の情報の文字（EditorGUILayout.LabelField）と同じ描き方にして、上下の位置をそろえる。
                GUIContent applied = new GUIContent(Loc.T("適用済み", "Applied"));
                float appliedWidth = EditorStyles.miniBoldLabel.CalcSize(applied).x + 4f;
                EditorGUILayout.LabelField(applied, EditorStyles.miniBoldLabel, GUILayout.Width(appliedWidth));
            }

            string text = action == PaneAction.Apply ? Loc.T("適用", "Apply") : Loc.T("元に戻す", "Revert");
            string tooltip = action == PaneAction.Apply
                ? Loc.T("この形式を、この素材の Android の Import 設定に適用します（確認のダイアログが出ます）。", "Applies this format to the Android Import settings of this texture (a confirmation dialog is shown).")
                : Loc.T("適用する前の設定に戻します。", "Reverts to the settings before applying.");
            GUIContent content = new GUIContent(text, canModify ? tooltip : busy);
            float width = EditorStyles.miniButton.CalcSize(content).x + 12f;
            using (new EditorGUI.DisabledScope(!canModify))
            {
                if (GUILayout.Button(content, EditorStyles.miniButton, GUILayout.Width(width)))
                {
                    OnPaneActionClicked(target, action);
                }
            }
        }

        private enum PaneAction
        {
            None,
            Apply,
            Revert,
        }

        private PaneAction GetPaneAction(PreviewTarget target)
        {
            bool isApplied = _appliedFormat != null;
            switch (target.Source)
            {
                case PreviewSource.Candidate:
                {
                    bool isAppliedFormat = isApplied && target.Candidate.Format.Name == _appliedFormat && (int)target.Candidate.Quality == _appliedQuality;
                    if (isAppliedFormat)
                    {
                        return PaneAction.Revert;
                    }

                    bool isCurrentSettings = !isApplied && IsCurrentSettings(target.Candidate);
                    return isCurrentSettings ? PaneAction.None : PaneAction.Apply;
                }

                case PreviewSource.Current:
                    // 適用の後に解析し直すと、現行が適用した形式になる。そのときは現行のペインで元に戻せるようにする。
                    return isApplied && _result.CurrentFormat == _appliedFormat && _result.CurrentQuality == _appliedQuality ? PaneAction.Revert : PaneAction.None;
                default:
                    return PaneAction.None;
            }
        }

        /// <summary>解析したときの今の設定（形式と品質）と同じ候補か（同じなら適用しても何も変わらない）。</summary>
        private bool IsCurrentSettings(CompressionCandidate candidate)
        {
            return _result.CurrentFormat == candidate.Format.Name && _result.CurrentQuality == (int)candidate.Quality;
        }

        private void OnPaneActionClicked(PreviewTarget target, PaneAction action)
        {
            // 再インポートを描画の途中で起こさないよう、描画が終わってから行う（解析ウィンドウと同じ）。
            if (action == PaneAction.Apply)
            {
                CompressionCandidate candidate = target.Candidate;
                EditorApplication.delayCall += () => ApplyFromPane(candidate);
                return;
            }

            EditorApplication.delayCall += RevertFromPane;
        }

        private void ApplyFromPane(CompressionCandidate candidate)
        {
            if (_result == null)
            {
                return;
            }

            if (!EditorUtility.DisplayDialog(
                Loc.T("この形式を適用", "Apply this format"),
                BuildApplyMessage(candidate),
                Loc.T("適用する", "Apply"),
                Loc.T("キャンセル", "Cancel")))
            {
                return;
            }

            ApplyReport report = _applier.ApplyCandidate(_result, candidate);
            ShowReport(report);
        }

        /// <summary>適用の確認の文: 形式・判定・容量の増減と、合格していない形式への注意。</summary>
        private string BuildApplyMessage(CompressionCandidate candidate)
        {
            string name = Path.GetFileName(_result.AssetPath);
            CandidateRecord record = ComparisonLabels.FindRecord(_result, candidate);
            string outcome = ComparisonLabels.DescribeOutcome(record);
            bool isRecommended = _result.Recommended.HasValue && _result.Recommended.Value.Equals(candidate);
            long bytes = record != null && record.PayloadBytes > 0
                ? record.PayloadBytes
                : AstcMemoryEstimator.CalculateTotalBytes(_result.Width, _result.Height, _result.MipCount, candidate.Format, _result.FaceCount);
            double percent = _result.CurrentBytes > 0 ? (bytes - _result.CurrentBytes) * 100.0 / _result.CurrentBytes : 0;
            string change = percent > 0.05
                ? Loc.T($"+{percent:0.#}%。容量が増えます", $"+{percent:0.#}%; the size increases")
                : percent < -0.05 ? $"{percent:0.#}%" : "±0%";

            string message = Loc.T(
                $"{name} を {candidate.Format.Name}（画質優先）に変更します。\n判定: {outcome}",
                $"Changes {name} to {candidate.Format.Name} (quality first).\nResult: {outcome}");
            if (isRecommended)
            {
                message += Loc.T("（推奨の形式です）", " (the recommended format)");
            }

            message += Loc.T(
                $"\nテクスチャのメモリ: {_result.CurrentBytes / BytesPerMiB:0.##} MiB → {bytes / BytesPerMiB:0.##} MiB（{change}）",
                $"\nTexture memory: {_result.CurrentBytes / BytesPerMiB:0.##} MiB → {bytes / BytesPerMiB:0.##} MiB ({change})");

            bool isPassed = record != null && record.Outcome == CandidateOutcome.Passed;
            if (record == null || record.Outcome == CandidateOutcome.NotEvaluated)
            {
                message += Loc.T(
                    "\n\nこの形式はまだ評価していないため、画質の基準を満たすか分かりません。画像を目で確かめてから適用してください。",
                    "\n\nThis format has not been evaluated yet, so it is unknown whether it meets the quality level. Check the image by eye before applying.");
            }
            else if (!isPassed)
            {
                message += Loc.T(
                    "\n\nこの形式は画質の基準を満たしていません。画像を目で確かめてから適用してください。",
                    "\n\nThis format does not meet the quality level. Check the image by eye before applying.");
            }

            if (_appliedFormat != null)
            {
                message += Loc.T(
                    $"\n\n今は {_appliedFormat} を適用しています。元に戻すと、最初に適用する前の設定に戻ります。",
                    $"\n\n{_appliedFormat} is applied now. Reverting returns to the settings before the first apply.");
            }

            return message + "\n\n" + AstcOptimizerWindow.ApplyRecordTooltip;
        }

        private void RevertFromPane()
        {
            if (_result == null)
            {
                return;
            }

            ApplyReport report = _applier.Restore(_result.Guid, false);
            if (report.Outcome == ApplyOutcome.Conflict)
            {
                string message = Loc.T(
                    $"{Path.GetFileName(report.AssetPath)}: {report.Message}\n\n元に戻しますか？",
                    $"{Path.GetFileName(report.AssetPath)}: {report.Message}\n\nRevert anyway?");
                if (!EditorUtility.DisplayDialog(Loc.T("元に戻す", "Revert"), message, Loc.T("元に戻す", "Revert"), Loc.T("キャンセル", "Cancel")))
                {
                    return;
                }

                report = _applier.Restore(_result.Guid, true);
            }

            ShowReport(report);
        }

        /// <summary>適用・元に戻すの結果を、ウィンドウの上部に出す（解析ウィンドウの一覧には、適用のイベントで反映される）。</summary>
        private void ShowReport(ApplyReport report)
        {
            string name = Path.GetFileName(report.AssetPath ?? _result.AssetPath);
            bool isDone = report.Outcome == ApplyOutcome.Applied || report.Outcome == ApplyOutcome.Restored;
            _notice = isDone ? (LocText)$"{name}: {report.Message}" : null;
            _error = isDone ? _error : (LocText)$"{name}: {report.Message}";
            _pendingEvaluation = isDone ? _pendingEvaluation : null;
            RefreshAppliedState();
            Repaint();
        }

        /// <summary>表示倍率だけを出す（表示範囲・pixelsPerPoint・生成回数などの開発用の情報は出さない）。</summary>
        private string BuildInfoText()
        {
            int mipWidth = (AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel) * _result.FaceCount);
            int mipHeight = AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel);
            Vector2 pane = _view.LastPaneSizeInPixels;
            float zoom = _state.GetEffectiveZoom(mipWidth, mipHeight, pane.x, pane.y);
            string mode = _state.ZoomMode == PreviewZoomMode.Fit ? Loc.T("（全体を表示）", " (fit to window)") : string.Empty;
            return Loc.T($"倍率 {zoom * 100f:0.#}%{mode}", $"Zoom {zoom * 100f:0.#}%{mode}");
        }

        /// <summary>画像の上に出す名前。現行は形式も付ける（例: 現行（ASTC_6x6））。差分の表示中は 2 枚目以降を差分の説明にする。</summary>
        private string[] GetPaneLabels()
        {
            string[] labels = new string[PaneCount];
            for (int i = 0; i < PaneCount; i++)
            {
                bool isHeatmap = _state.IsHeatmapVisible && i > 0;
                labels[i] = isHeatmap ? GetHeatmapLabel() : GetPaneLabel(_targets[_paneIndices[i]]);
            }

            return labels;
        }

        /// <summary>差分のペインの説明。法線マップとデータ用テクスチャは、何の違いかを付ける。</summary>
        private string GetHeatmapLabel()
        {
            switch (_result.Usage)
            {
                case TextureUsage.NormalMap:
                    return Loc.T(
                        "差分（A との法線の向きの違い。黒=同じ → 青 → 緑 → 黄 → 赤=10 度以上）",
                        "Diff (normal direction difference from A. black = same → blue → green → yellow → red = 10 degrees or more)");
                case TextureUsage.LinearData:
                    return Loc.T(
                        "差分（A との値の違い。R・G・B・A のうち最大。黒=同じ → 青 → 緑 → 黄 → 赤=0.1 以上）",
                        "Diff (value difference from A, max of R, G, B, A. black = same → blue → green → yellow → red = 0.1 or more)");
                default:
                    return HeatmapLabel;
            }
        }

        private string GetPaneLabel(PreviewTarget target)
        {
            return target.Source == PreviewSource.Current
                ? Loc.T($"現行（{_result.CurrentFormat}）", $"Current ({_result.CurrentFormat})")
                : target.DisplayName;
        }

        private PreviewTexture[] GetShownTextures()
        {
            PreviewTexture[] shown = new PreviewTexture[PaneCount];
            for (int i = 0; i < PaneCount; i++)
            {
                bool isHeatmap = _state.IsHeatmapVisible && i > 0 && i < _heatmaps.Length;
                shown[i] = isHeatmap ? _heatmaps[i] : (i < _textures.Length ? _textures[i] : null);
            }

            return shown;
        }

        private void OnTargetChanged(List<int> paneIndices)
        {
            _paneIndices = paneIndices;
            LoadSelected();
        }

        private void OnFitClicked()
        {
            _highlightTile = null;
            _state.SetFit((AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel) * _result.FaceCount), AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel));
        }

        private void OnZoomClicked(float zoom)
        {
            _highlightTile = null;
            Vector2 pane = _view.LastPaneSizeInPixels;
            _state.SetFixedZoom(zoom, (AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel) * _result.FaceCount), AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel), pane.x, pane.y);
        }

        private void OnToggleClicked()
        {
            _state.ToggleNext(PaneCount);
        }

        /// <summary>
        /// 「最も劣化した場所へ」の対象のペイン: 最後のペインから順に見て、参照（元画像）ではない最初のペイン。
        /// すべて参照なら -1（ボタンを押せない）。
        /// </summary>
        private int GetWorstTargetPane()
        {
            for (int i = PaneCount - 1; i >= 0; i--)
            {
                if (_targets[_paneIndices[i]].Source != PreviewSource.Reference)
                {
                    return i;
                }
            }

            return -1;
        }

        /// <summary>対象のペイン（<see cref="GetWorstTargetPane"/>）の測定値で、元画像との差が最も大きい場所を拡大して枠で示す。</summary>
        private void OnWorstTileClicked()
        {
            ShowWorstTile();
        }

        private bool IsHdr => _result != null && _result.Usage == TextureUsage.HdrColor && _result.HdrExposures != null && _result.HdrExposures.Length > 0;

        /// <summary>
        /// HDR の素材の露出の欄。HDR の値は画面にそのまま出せないので、選んだ露出を掛けた画像を見比べる。
        /// 劣化の見え方は露出で変わる（暗い部分の崩れは、明るい露出で見える）。
        /// </summary>
        private void DrawExposurePopup()
        {
            if (!IsHdr)
            {
                return;
            }

            int[] exposures = _result.HdrExposures;
            GUIContent[] labels = exposures
                .Select(ev => new GUIContent(
                    Loc.T($"露出 {ev:+0;-0;0} EV", $"Exposure {ev:+0;-0;0} EV"),
                    Loc.T(
                        "HDR の画像に掛ける露出。評価は、ここに並ぶ範囲の露出で行い、一番悪い値で判定している",
                        "The exposure applied to the HDR image. The evaluation uses the exposures in this range and judges by the worst value")))
                .ToArray();
            int index = Math.Max(0, Array.IndexOf(exposures, _state.Exposure));
            int selected = EditorGUILayout.Popup(index, labels, EditorStyles.toolbarPopup, GUILayout.Width(110f));
            _state.Exposure = exposures[selected];
        }

        /// <summary>開いたときの露出: 最も劣化した場所の対象で一番悪かった露出。分からなければ範囲の中央。</summary>
        private int GetInitialExposure()
        {
            if (!IsHdr)
            {
                return 0;
            }

            int pane = GetWorstTargetPane();
            if (pane >= 0 && ComparisonLabels.TryGetWorstExposure(_targets[_paneIndices[pane]], _result, _state.MipLevel, out int exposure))
            {
                return exposure;
            }

            return _result.HdrExposures[_result.HdrExposures.Length / 2];
        }

        private void OnEvaluateClicked()
        {
            // 評価はインポートを伴うため、描画の途中ではなく描画の後に行う。
            EditorApplication.delayCall += EvaluatePendingCandidate;
        }

        private void ShowWorstTile()
        {
            int last = GetWorstTargetPane();
            _pendingEvaluation = null;
            if (last < 0)
            {
                _error = Loc.Text(
                    "元画像（比べる基準）しか並んでいないため、最も劣化した場所はありません。",
                    "Only the original image (the comparison baseline) is shown, so there is no worst area.");
                return;
            }

            PreviewTarget target = _targets[_paneIndices[last]];

            if (!ComparisonLabels.TryGetWorstTile(target, _result, _state.MipLevel, out RectInt tile))
            {
                _error = Loc.Text(
                    $"{PaneLetters[last]} はまだ評価していない形式のため、最も劣化した場所を表示できません。",
                    $"{PaneLetters[last]} is a format that has not been evaluated yet, so its worst area cannot be shown.");
                if (target.Source == PreviewSource.Candidate)
                {
                    _pendingEvaluation = target.Candidate;
                }

                return;
            }

            _error = null;

            // HDR の素材では、一番悪かった露出に切り替えてから場所を示す。
            if (IsHdr && ComparisonLabels.TryGetWorstExposure(target, _result, _state.MipLevel, out int worstExposure))
            {
                _state.Exposure = worstExposure;
            }

            int mipWidth = (AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel) * _result.FaceCount);
            int mipHeight = AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel);
            Vector2 pane = _view.LastPaneSizeInPixels;

            // 枠に余白を付けて、画面いっぱいになる倍率にする（今の倍率には依らない）。
            // 画面は常に画像で埋めるので、枠が画像の端にあるときは中央ではなく端に寄せて表示する。
            // 枠（余白付き）は表示範囲より小さいので、端に寄せても枠は画面からはみ出さない。
            float zoom = TextureComparisonViewportState.GetZoomToFillRegion(tile.size, pane.x, pane.y);
            _state.SetFixedZoom(zoom, mipWidth, mipHeight, pane.x, pane.y);
            _state.CenterOn(tile.center, mipWidth, mipHeight, pane.x, pane.y);
            _highlightTile = tile;
        }

        /// <summary>
        /// 未評価の形式を評価する（解析と同じ処理で、探索で評価しなかった形式だけを追加で測る。判定は変わらない）。
        /// 評価できたら結果を差し替え（解析ウィンドウの一覧にも反映）、そのまま最も劣化した場所を表示する。
        /// </summary>
        private void EvaluatePendingCandidate()
        {
            if (!_pendingEvaluation.HasValue || _result == null || AnalysisJobRunner.IsRunning)
            {
                return;
            }

            CompressionCandidate candidate = _pendingEvaluation.Value;
            TextureAnalysisSettings settings = new TextureAnalysisSettings
            {
                Cache = new LocalCacheStore(),
                Profile = _result.Profile ?? QualityProfile.CreateStandard(),
                Search = new SearchSettings { Mode = SearchMode.Best },
                ExtraCandidates = new[] { candidate },
            };

            OptimizationResult evaluated;
            try
            {
                EditorUtility.DisplayProgressBar(
                    WindowTitle,
                    Loc.T($"{candidate.Format.Name} を評価中（数秒かかります）", $"Evaluating {candidate.Format.Name} (takes a few seconds)"),
                    0.5f);
                evaluated = TextureAnalyzer.Analyze(_result.Guid, settings, CancellationToken.None);
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            CandidateRecord record = ComparisonLabels.FindRecord(evaluated, candidate);
            if (record?.Metrics == null || record.Metrics.Status != CandidateEvaluationStatus.Evaluated)
            {
                _pendingEvaluation = null;
                _error = Loc.Text($"{candidate.Format.Name} を評価できませんでした: ", $"Could not evaluate {candidate.Format.Name}: ")
                    + (record?.Metrics?.FailureReason ?? evaluated.Reason);
                Repaint();
                return;
            }

            _result = evaluated;
            AnalysisJobRunner.Current?.TryReplaceResult(evaluated);
            ShowWorstTile();
            Repaint();
        }

        /// <summary>各ペインの対象を読み込む（明示操作時のみ）。保持は表示中の対象だけ。</summary>
        private void LoadSelected()
        {
            _error = null;
            _pendingEvaluation = null;
            _highlightTile = null;
            PreviewTarget[] targets = _paneIndices.Select(index => _targets[index]).ToArray();
            _images = new PreviewImage[targets.Length];
            try
            {
                string names = string.Join(" / ", targets.Select(target => target.DisplayName));
                EditorUtility.DisplayProgressBar(
                    WindowTitle,
                    Loc.T($"比較画像を生成中: {names}", $"Generating comparison images: {names}"),
                    0.5f);
                for (int i = 0; i < targets.Length; i++)
                {
                    _images[i] = _provider.Load(targets[i]);
                }

                _provider.Retain(targets);
            }
            catch (Exception exception)
            {
                _images = new PreviewImage[targets.Length];
                _error = Loc.Text("比較画像を生成できない: ", "Cannot generate comparison images: ") + exception.Message;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            InvalidateDisplay();
        }

        /// <summary>表示用テクスチャを必要なときだけ作り直す（パン・ズーム・切替では作り直さない）。</summary>
        private void EnsureDisplayTextures()
        {
            if (_images.Length != PaneCount || _images.Any(image => image == null))
            {
                return;
            }

            string targetsKey = string.Join("|", _paneIndices.Select(index => _targets[index].Key));
            string key = $"{targetsKey}|{_state.MipLevel}|{_state.Channel}|{_state.Background}|{_state.Exposure}";
            if (key != _displayKey)
            {
                DestroyDisplayTextures();
                _textures = new PreviewTexture[PaneCount];
                for (int i = 0; i < PaneCount; i++)
                {
                    DecodedMip mip = _provider.GetMip(_images[i], _state.MipLevel, _state.Exposure);
                    _textures[i] = PreviewTextureBuilder.BuildDisplay(mip, _images[i].IsDisplaySrgb, _state.Channel, _state.Background, _state.Filter, _result.Usage, _normalEncoding, _result.FaceCount);
                }

                _displayKey = key;
            }

            EnsureHeatmaps();

            // 補間の切替はテクスチャの設定だけで済ませる（全ペイン同条件）。
            FilterMode filterMode = _state.Filter == PreviewFilter.Point ? FilterMode.Point : FilterMode.Bilinear;
            foreach (PreviewTexture texture in _textures.Concat(_heatmaps).Where(texture => texture != null))
            {
                texture.SetFilter(filterMode);
            }
        }

        /// <summary>
        /// 差分ヒートマップ（2 枚目以降の各ペインと A の違い）は表示するときに 1 度だけ作り、A・そのペイン・mip が変わるまで使い回す
        /// （表示の ON/OFF では作り直さない）。
        /// </summary>
        private void EnsureHeatmaps()
        {
            if (!_state.IsHeatmapVisible)
            {
                return;
            }

            if (_heatmaps.Length != PaneCount)
            {
                DestroyHeatmaps();
                _heatmaps = new PreviewTexture[PaneCount];
                _heatmapKeys = new string[PaneCount];
            }

            DecodedMip first = _provider.GetMip(_images[0], _state.MipLevel, _state.Exposure);
            for (int i = 1; i < PaneCount; i++)
            {
                string key = $"{_targets[_paneIndices[0]].Key}|{_targets[_paneIndices[i]].Key}|{_state.MipLevel}|{_state.Exposure}";
                if (_heatmapKeys[i] == key)
                {
                    continue;
                }

                if (_heatmaps[i] != null)
                {
                    _heatmaps[i].Destroy();
                }

                DecodedMip other = _provider.GetMip(_images[i], _state.MipLevel, _state.Exposure);
                _provider.RecordMetricsComputation();
                _heatmaps[i] = PreviewTextureBuilder.BuildHeatmap(first, other, _state.Filter, _result.Usage, _normalEncoding, _result.FaceCount);
                _heatmapKeys[i] = key;
            }
        }

        private void DestroyHeatmaps()
        {
            foreach (PreviewTexture heatmap in _heatmaps.Where(texture => texture != null))
            {
                heatmap.Destroy();
            }

            _heatmaps = Array.Empty<PreviewTexture>();
            _heatmapKeys = Array.Empty<string>();
        }

        private void InvalidateDisplay()
        {
            _displayKey = null;
            DestroyDisplayTextures();
            DestroyHeatmaps();
        }

        private void DestroyDisplayTextures()
        {
            foreach (PreviewTexture texture in _textures.Where(texture => texture != null))
            {
                texture.Destroy();
            }

            _textures = Array.Empty<PreviewTexture>();
        }

        private void ReleaseAll()
        {
            DestroyDisplayTextures();
            DestroyHeatmaps();
            _displayKey = null;
            _provider?.Dispose();
            _provider = null;
            _images = Array.Empty<PreviewImage>();
        }
    }
}
