using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// フル解像度・原寸比較ウィンドウ（仕様第9.2節）。Optimizer ウィンドウから明示操作で開く。
    /// 画像の生成は「開く」「A/B の対象変更」「mip 変更」のときだけ行い、パン・ズーム・A/B 切替・表示設定の変更では行わない。
    /// </summary>
    public sealed class TextureComparisonWindow : EditorWindow
    {
        private static readonly float[] ZoomButtons = { 1f, 2f, 4f, 8f };

        private readonly TextureComparisonView _view = new TextureComparisonView();

        private OptimizationResult _result;
        private TexturePreviewProvider _provider;
        private List<PreviewTarget> _targets = new List<PreviewTarget>();
        private int _firstIndex;
        private int _secondIndex;
        private PreviewImage _firstImage;
        private PreviewImage _secondImage;
        private TextureComparisonViewportState _state = new TextureComparisonViewportState();

        private Texture2D _firstTexture;
        private Texture2D _secondTexture;
        private string _displayKey;

        // 差分ヒートマップ（A・B・mip が同じ間は使い回す）。
        private Texture2D _heatmapTexture;
        private string _heatmapKey;

        private string _error;

        public static void Open(OptimizationResult result, PreviewTarget first, PreviewTarget second)
        {
            TextureComparisonWindow window = GetWindow<TextureComparisonWindow>(false, "ASTC 比較", true);
            window.minSize = new Vector2(480f, 320f);
            window.SetResult(result, first, second);
        }

        private void OnDisable()
        {
            ReleaseAll();
        }

        private void SetResult(OptimizationResult result, PreviewTarget first, PreviewTarget second)
        {
            ReleaseAll();
            _result = result;
            _provider = new TexturePreviewProvider(result.Guid);
            _targets = ComparisonLabels.GetTargets();
            _firstIndex = Math.Max(0, _targets.IndexOf(first));
            _secondIndex = Math.Max(0, _targets.IndexOf(second));
            _state = new TextureComparisonViewportState();
            _state.SetFit(result.Width, result.Height);
            LoadSelected();
        }

        private void OnGUI()
        {
            if (_result == null || _provider == null)
            {
                EditorGUILayout.HelpBox("比較する結果がありません。Tools/ASTC Texture Optimizer から解析し、「比較」を押してください（Editor の再読込後は結果が破棄されます）。", MessageType.Info);
                return;
            }

            EditorGUILayout.LabelField(_result.AssetPath + "（Assets/ only）", EditorStyles.boldLabel);
            DrawTargetSelector();
            DrawDisplayToolbar();
            if (!string.IsNullOrEmpty(_error))
            {
                EditorGUILayout.HelpBox(_error, MessageType.Error);
            }

            DrawLabels();

            // 情報行は描画後のペイン寸法で計算するため、位置だけ先に確保して描画後に書く。
            Rect infoRect = EditorGUILayout.GetControlRect();
            Rect area = GUILayoutUtility.GetRect(10f, 10000f, 10f, 10000f, GUILayout.ExpandWidth(true), GUILayout.ExpandHeight(true));
            EnsureDisplayTextures();
            int mipWidth = AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel);
            int mipHeight = AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel);
            Texture2D secondShown = _state.IsHeatmapVisible ? _heatmapTexture : _secondTexture;
            bool isChanged = _view.Draw(area, _firstTexture, secondShown, GetFirstLabel(), GetSecondLabel(), mipWidth, mipHeight, _state);
            EditorGUI.LabelField(infoRect, BuildInfoText(), EditorStyles.miniLabel);
            if (isChanged)
            {
                Repaint();
            }
        }

        private void DrawTargetSelector()
        {
            string[] names = _targets.Select(target => ComparisonLabels.GetOptionName(target, _result)).ToArray();
            EditorGUILayout.BeginHorizontal();
            int first = EditorGUILayout.Popup("A", _firstIndex, names);
            int second = EditorGUILayout.Popup("B", _secondIndex, names);
            EditorGUILayout.EndHorizontal();
            if (first != _firstIndex || second != _secondIndex)
            {
                OnTargetChanged(first, second);
            }
        }

        private void DrawDisplayToolbar()
        {
            EditorGUILayout.BeginHorizontal(EditorStyles.toolbar);
            string[] mipNames = Enumerable.Range(0, Math.Max(1, _result.MipCount))
                .Select(mip => $"mip {mip} ({AstcMemoryEstimator.GetMipWidth(_result.Width, mip)}x{AstcMemoryEstimator.GetMipHeight(_result.Height, mip)})")
                .ToArray();
            int mipLevel = EditorGUILayout.Popup(_state.MipLevel, mipNames, EditorStyles.toolbarPopup, GUILayout.Width(140f));
            if (mipLevel != _state.MipLevel)
            {
                OnMipChanged(mipLevel);
            }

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

            _state.Filter = (PreviewFilter)EditorGUILayout.EnumPopup(_state.Filter, EditorStyles.toolbarPopup, GUILayout.Width(70f));
            _state.Channel = (PreviewChannel)EditorGUILayout.EnumPopup(_state.Channel, EditorStyles.toolbarPopup, GUILayout.Width(55f));
            _state.Background = (PreviewBackground)EditorGUILayout.EnumPopup(_state.Background, EditorStyles.toolbarPopup, GUILayout.Width(70f));
            _state.Layout = (PreviewLayout)EditorGUILayout.EnumPopup(_state.Layout, EditorStyles.toolbarPopup, GUILayout.Width(85f));
            if (GUILayout.Button("A/B 切替 (Space)", EditorStyles.toolbarButton))
            {
                OnToggleClicked();
            }

            _state.IsHeatmapVisible = GUILayout.Toggle(_state.IsHeatmapVisible, "差分", EditorStyles.toolbarButton);
            if (GUILayout.Button("最悪タイルへ", EditorStyles.toolbarButton))
            {
                OnWorstTileClicked();
            }

            GUILayout.FlexibleSpace();
            EditorGUILayout.EndHorizontal();
        }

        private void DrawLabels()
        {
            EditorGUILayout.LabelField("A: " + ComparisonLabels.Describe(_targets[_firstIndex], _firstImage, _result, _state.MipLevel), EditorStyles.miniLabel);
            EditorGUILayout.LabelField("B: " + ComparisonLabels.Describe(_targets[_secondIndex], _secondImage, _result, _state.MipLevel), EditorStyles.miniLabel);
        }

        private string BuildInfoText()
        {
            int mipWidth = AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel);
            int mipHeight = AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel);
            Vector2 pane = _view.LastPaneSizeInPixels;
            float zoom = _state.GetEffectiveZoom(mipWidth, mipHeight, pane.x, pane.y);
            RectInt visible = _state.GetVisibleTexelRange(mipWidth, mipHeight, pane.x, pane.y);
            string mode = _state.ZoomMode == PreviewZoomMode.Fit ? "Fit " : string.Empty;
            string text = $"倍率 {mode}{zoom * 100f:0.#}%（1 テクセル = {zoom:0.###} 物理ピクセル） | 表示サイズ {mipWidth * zoom:0}x{mipHeight * zoom:0} px | "
                + $"表示範囲 x {visible.xMin}-{visible.xMax}, y {visible.yMin}-{visible.yMax} | pixelsPerPoint {_view.LastPixelsPerPoint:0.##} | "
                + $"生成 {_provider.Counters.ImportCount} / 復号 {_provider.Counters.DecodeCount} / 指標 {_provider.Counters.MetricsCount}";
            return text;
        }

        private string GetFirstLabel()
        {
            return _targets[_firstIndex].Name;
        }

        private string GetSecondLabel()
        {
            return _state.IsHeatmapVisible ? "差分 ΔE2000（A と B）" : _targets[_secondIndex].Name;
        }

        private void OnTargetChanged(int first, int second)
        {
            _firstIndex = first;
            _secondIndex = second;
            LoadSelected();
        }

        private void OnMipChanged(int mipLevel)
        {
            _state.ChangeMip(mipLevel);
        }

        private void OnFitClicked()
        {
            _state.SetFit(AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel), AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel));
        }

        private void OnZoomClicked(float zoom)
        {
            Vector2 pane = _view.LastPaneSizeInPixels;
            _state.SetFixedZoom(zoom, AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel), AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel), pane.x, pane.y);
        }

        private void OnToggleClicked()
        {
            _state.IsShowingB = !_state.IsShowingB;
        }

        private void OnWorstTileClicked()
        {
            if (!ComparisonLabels.TryGetWorstTileCenter(_targets[_secondIndex], _result, _state.MipLevel, out Vector2 center))
            {
                _error = "B の局所指標がない（未評価）ため、最悪タイルを表示できない";
                return;
            }

            int mipWidth = AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel);
            int mipHeight = AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel);
            Vector2 pane = _view.LastPaneSizeInPixels;
            if (_state.ZoomMode == PreviewZoomMode.Fit)
            {
                _state.SetFixedZoom(4f, mipWidth, mipHeight, pane.x, pane.y);
            }

            _state.CenterOn(center, mipWidth, mipHeight, pane.x, pane.y);
        }

        /// <summary>A/B の対象を読み込む（明示操作時のみ）。保持は表示中の 2 つだけ。</summary>
        private void LoadSelected()
        {
            _error = null;
            PreviewTarget first = _targets[_firstIndex];
            PreviewTarget second = _targets[_secondIndex];
            try
            {
                EditorUtility.DisplayProgressBar("ASTC 比較", $"比較画像を生成中: {first.Name} / {second.Name}", 0.5f);
                _firstImage = _provider.Load(first);
                _secondImage = _provider.Load(second);
                _provider.Retain(first, second);
            }
            catch (Exception exception)
            {
                _firstImage = null;
                _secondImage = null;
                _error = "比較画像を生成できない: " + exception.Message;
            }
            finally
            {
                EditorUtility.ClearProgressBar();
            }

            InvalidateDisplay();
        }

        /// <summary>表示用テクスチャを必要なときだけ作り直す（パン・ズーム・A/B 切替では作り直さない）。</summary>
        private void EnsureDisplayTextures()
        {
            if (_firstImage == null || _secondImage == null)
            {
                return;
            }

            string pairKey = $"{_targets[_firstIndex].Name}|{_targets[_secondIndex].Name}|{_state.MipLevel}";
            string key = $"{pairKey}|{_state.Channel}|{_state.Background}";
            if (key != _displayKey)
            {
                DestroyDisplayTextures();
                DecodedMip first = _provider.GetMip(_firstImage, _state.MipLevel);
                DecodedMip second = _provider.GetMip(_secondImage, _state.MipLevel);
                _firstTexture = PreviewTextureBuilder.BuildDisplay(first, _firstImage.IsSrgb, _state.Channel, _state.Background, _state.Filter);
                _secondTexture = PreviewTextureBuilder.BuildDisplay(second, _secondImage.IsSrgb, _state.Channel, _state.Background, _state.Filter);
                _displayKey = key;
            }

            EnsureHeatmap(pairKey);

            // 補間の切替はテクスチャの設定だけで済ませる（左右同条件）。
            FilterMode filterMode = _state.Filter == PreviewFilter.Point ? FilterMode.Point : FilterMode.Bilinear;
            _firstTexture.filterMode = filterMode;
            _secondTexture.filterMode = filterMode;
            if (_heatmapTexture != null)
            {
                _heatmapTexture.filterMode = filterMode;
            }
        }

        /// <summary>差分ヒートマップは表示するときに 1 度だけ作り、A・B・mip が変わるまで使い回す（表示の ON/OFF では作り直さない）。</summary>
        private void EnsureHeatmap(string pairKey)
        {
            bool isNeeded = _state.IsHeatmapVisible && _heatmapKey != pairKey;
            if (!isNeeded)
            {
                return;
            }

            DestroyHeatmap();
            DecodedMip first = _provider.GetMip(_firstImage, _state.MipLevel);
            DecodedMip second = _provider.GetMip(_secondImage, _state.MipLevel);
            _provider.RecordMetricsComputation();
            _heatmapTexture = PreviewTextureBuilder.BuildHeatmap(first, second, _state.Filter);
            _heatmapKey = pairKey;
        }

        private void DestroyHeatmap()
        {
            if (_heatmapTexture != null)
            {
                Object.DestroyImmediate(_heatmapTexture);
            }

            _heatmapTexture = null;
            _heatmapKey = null;
        }

        private void InvalidateDisplay()
        {
            _displayKey = null;
            DestroyDisplayTextures();
            DestroyHeatmap();
        }

        private void DestroyDisplayTextures()
        {
            if (_firstTexture != null)
            {
                Object.DestroyImmediate(_firstTexture);
            }

            if (_secondTexture != null)
            {
                Object.DestroyImmediate(_secondTexture);
            }

            _firstTexture = null;
            _secondTexture = null;
        }

        private void ReleaseAll()
        {
            DestroyDisplayTextures();
            DestroyHeatmap();
            _displayKey = null;
            _provider?.Dispose();
            _provider = null;
            _firstImage = null;
            _secondImage = null;
        }
    }
}
