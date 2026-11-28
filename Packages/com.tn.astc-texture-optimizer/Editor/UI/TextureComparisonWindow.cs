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
        // 倍率ボタンは原寸（100%）だけ。それ以上の拡大はマウスホイールで行う。
        private static readonly float[] ZoomButtons = { 1f };

        /// <summary>「B の最も劣化した場所へ」で使う最低倍率。</summary>
        private const float WorstTileMinimumZoom = 4f;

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

        /// <summary>
        /// 「B の最も劣化した場所へ」で示す範囲（画像座標）。A/B の対象を変えたとき、Fit・100% を押したときに消す
        /// （ドラッグやホイールでの移動・拡大縮小では残す）。
        /// </summary>
        private RectInt? _highlightTile;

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

            EditorGUILayout.LabelField(_result.AssetPath, EditorStyles.boldLabel);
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
            bool isChanged = _view.Draw(area, _firstTexture, secondShown, GetFirstLabel(), GetSecondLabel(), mipWidth, mipHeight, _state, _highlightTile);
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

            _state.Channel = (PreviewChannel)EditorGUILayout.EnumPopup(_state.Channel, EditorStyles.toolbarPopup, GUILayout.Width(55f));
            _state.Background = (PreviewBackground)EditorGUILayout.EnumPopup(_state.Background, EditorStyles.toolbarPopup, GUILayout.Width(70f));
            _state.Layout = (PreviewLayout)EditorGUILayout.EnumPopup(_state.Layout, EditorStyles.toolbarPopup, GUILayout.Width(85f));
            if (GUILayout.Button("A/B 切替 (Space)", EditorStyles.toolbarButton))
            {
                OnToggleClicked();
            }

            _state.IsHeatmapVisible = GUILayout.Toggle(_state.IsHeatmapVisible, "差分", EditorStyles.toolbarButton);
            GUIContent worstButton = new GUIContent("B の最も劣化した場所へ", "B の画像で元画像との差が最も大きい場所を拡大して表示する");
            if (GUILayout.Button(worstButton, EditorStyles.toolbarButton))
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

        /// <summary>表示倍率だけを出す（表示範囲・pixelsPerPoint・生成回数などの開発用の情報は出さない）。</summary>
        private string BuildInfoText()
        {
            int mipWidth = AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel);
            int mipHeight = AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel);
            Vector2 pane = _view.LastPaneSizeInPixels;
            float zoom = _state.GetEffectiveZoom(mipWidth, mipHeight, pane.x, pane.y);
            string mode = _state.ZoomMode == PreviewZoomMode.Fit ? "（全体を表示）" : string.Empty;
            return $"倍率 {zoom * 100f:0.#}%{mode}";
        }

        private string GetFirstLabel()
        {
            return _targets[_firstIndex].DisplayName;
        }

        private string GetSecondLabel()
        {
            return _state.IsHeatmapVisible ? "差分（A と B の色の違い。黒=同じ → 青 → 緑 → 黄 → 赤=大きく違う）" : _targets[_secondIndex].DisplayName;
        }

        private void OnTargetChanged(int first, int second)
        {
            _firstIndex = first;
            _secondIndex = second;
            LoadSelected();
        }

        private void OnFitClicked()
        {
            _highlightTile = null;
            _state.SetFit(AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel), AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel));
        }

        private void OnZoomClicked(float zoom)
        {
            _highlightTile = null;
            Vector2 pane = _view.LastPaneSizeInPixels;
            _state.SetFixedZoom(zoom, AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel), AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel), pane.x, pane.y);
        }

        private void OnToggleClicked()
        {
            _state.IsShowingB = !_state.IsShowingB;
        }

        private void OnWorstTileClicked()
        {
            if (!ComparisonLabels.TryGetWorstTile(_targets[_secondIndex], _result, _state.MipLevel, out RectInt tile))
            {
                _error = "B はまだ評価していない形式のため、最も劣化した場所を表示できません。";
                return;
            }

            int mipWidth = AstcMemoryEstimator.GetMipWidth(_result.Width, _state.MipLevel);
            int mipHeight = AstcMemoryEstimator.GetMipHeight(_result.Height, _state.MipLevel);
            Vector2 pane = _view.LastPaneSizeInPixels;

            // 100% などの低い倍率では位置がずれるだけで場所が分からないため、少なくとも 400% に拡大し、枠で示す。
            float zoom = _state.GetEffectiveZoom(mipWidth, mipHeight, pane.x, pane.y);
            if (zoom < WorstTileMinimumZoom)
            {
                _state.SetFixedZoom(WorstTileMinimumZoom, mipWidth, mipHeight, pane.x, pane.y);
            }

            _state.CenterOn(tile.center, mipWidth, mipHeight, pane.x, pane.y);
            _highlightTile = tile;
        }

        /// <summary>A/B の対象を読み込む（明示操作時のみ）。保持は表示中の 2 つだけ。</summary>
        private void LoadSelected()
        {
            _error = null;
            _highlightTile = null;
            PreviewTarget first = _targets[_firstIndex];
            PreviewTarget second = _targets[_secondIndex];
            try
            {
                EditorUtility.DisplayProgressBar("ASTC 比較", $"比較画像を生成中: {first.DisplayName} / {second.DisplayName}", 0.5f);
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
