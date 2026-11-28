using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 比較ペインの描画と入力（IMGUI、仕様第9.2節(2)(3)）。左右は同じ ViewportState と同じペイン寸法を使う。
    /// 描画矩形は物理ピクセルで計算し、pixelsPerPoint で GUI point に換算する。画像の圧縮・復号・指標計算は行わない。
    /// </summary>
    public sealed class TextureComparisonView
    {
        private const float PaneGap = 2f;
        private const float ScrollbarSize = 14f;

        private const float HighlightThickness = 2f;

        private static readonly Color HighlightColor = new Color(1f, 0.2f, 0.9f);

        private static GUIStyle _labelStyle;

        private RectInt? _highlight;

        /// <summary>直前に描画したペイン（物理ピクセル）の大きさ。ボタン操作での倍率変更に使う。</summary>
        public Vector2 LastPaneSizeInPixels { get; private set; } = new Vector2(1f, 1f);

        public float LastPixelsPerPoint { get; private set; } = 1f;

        /// <param name="first">左ペイン（Toggle では A）の表示テクスチャ。</param>
        /// <param name="second">右ペイン（Toggle では B）の表示テクスチャ。</param>
        /// <returns>表示状態を変えた（再描画が必要）なら true。</returns>
        /// <param name="highlight">枠で示す範囲（画像座標。左下が原点）。null なら枠を描かない。</param>
        public bool Draw(Rect area, Texture first, Texture second, string firstLabel, string secondLabel, int textureWidth, int textureHeight, TextureComparisonViewportState state, RectInt? highlight = null)
        {
            _highlight = highlight;
            float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
            LastPixelsPerPoint = pixelsPerPoint;

            Rect content = new Rect(area.x, area.y, area.width - ScrollbarSize, area.height - ScrollbarSize);
            bool isSideBySide = state.Layout == PreviewLayout.SideBySide;
            float paneWidth = isSideBySide ? (content.width - PaneGap) / 2f : content.width;
            Rect firstPane = PixelGrid.SnapPane(new Rect(content.x, content.y, paneWidth, content.height), pixelsPerPoint);
            Rect secondPane = PixelGrid.SnapPane(new Rect(content.x + paneWidth + PaneGap, content.y, paneWidth, content.height), pixelsPerPoint);

            // 左右ペインは同じ寸法にする（端数で 1 ピクセルずれないよう、小さい方に合わせる）。
            Vector2 paneSize = PixelGrid.PaneSizeInPixels(firstPane, pixelsPerPoint);
            if (isSideBySide)
            {
                Vector2 secondSize = PixelGrid.PaneSizeInPixels(secondPane, pixelsPerPoint);
                paneSize = Vector2.Min(paneSize, secondSize);
            }

            LastPaneSizeInPixels = paneSize;

            if (isSideBySide)
            {
                DrawPane(firstPane, paneSize, first, firstLabel, textureWidth, textureHeight, state, pixelsPerPoint, _highlight);
                DrawPane(secondPane, paneSize, second, secondLabel, textureWidth, textureHeight, state, pixelsPerPoint, _highlight);
            }
            else
            {
                Texture shown = state.IsShowingB ? second : first;
                string label = state.IsShowingB ? "B: " + secondLabel : "A: " + firstLabel;
                DrawPane(firstPane, paneSize, shown, label, textureWidth, textureHeight, state, pixelsPerPoint, _highlight);
            }

            bool isChanged = DrawScrollbars(area, content, paneSize, textureWidth, textureHeight, state);
            isChanged |= HandleInput(content, firstPane, secondPane, paneSize, textureWidth, textureHeight, state, pixelsPerPoint);
            return isChanged;
        }

        private static void DrawPane(Rect pane, Vector2 paneSize, Texture texture, string label, int textureWidth, int textureHeight, TextureComparisonViewportState state, float pixelsPerPoint, RectInt? highlight)
        {
            EditorGUI.DrawRect(pane, new Color(0.16f, 0.16f, 0.16f));
            if (texture != null)
            {
                Rect imagePixels = state.GetImageRect(textureWidth, textureHeight, paneSize.x, paneSize.y);
                Rect imagePoints = PixelGrid.PixelsToPoints(imagePixels, pixelsPerPoint);
                GUI.BeginClip(new Rect(pane.x, pane.y, paneSize.x / pixelsPerPoint, paneSize.y / pixelsPerPoint));
                GUI.DrawTexture(imagePoints, texture, ScaleMode.StretchToFill, false);
                if (highlight.HasValue)
                {
                    DrawHighlight(imagePixels, highlight.Value, textureWidth, pixelsPerPoint);
                }

                GUI.EndClip();
            }

            // 寸法の計算と描画に同じスタイルを使い、高さは 1 行分を確保する（日本語の文字が枠からはみ出さないように）。
            GUIContent content = new GUIContent(label);
            GUIStyle style = LabelStyle;
            Vector2 size = style.CalcSize(content);
            float height = Mathf.Max(size.y, EditorGUIUtility.singleLineHeight);
            Rect labelRect = new Rect(pane.x + 4f, pane.y + 4f, size.x + 8f, height + 2f);
            EditorGUI.DrawRect(labelRect, new Color(0f, 0f, 0f, 0.6f));
            GUI.Label(new Rect(labelRect.x + 4f, labelRect.y + 1f, size.x, height), content, style);
        }

        /// <summary>
        /// 画像座標（左下が原点）の範囲を、ペイン内（クリップ済み、左上が原点）に枠で描く。
        /// </summary>
        private static void DrawHighlight(Rect imagePixels, RectInt tile, int textureWidth, float pixelsPerPoint)
        {
            float zoom = imagePixels.width / textureWidth;
            float textureHeight = imagePixels.height / zoom;
            Rect tilePixels = new Rect(
                imagePixels.x + (tile.x * zoom),
                imagePixels.y + ((textureHeight - tile.yMax) * zoom),
                tile.width * zoom,
                tile.height * zoom);
            Rect r = PixelGrid.PixelsToPoints(tilePixels, pixelsPerPoint);
            float t = HighlightThickness;
            EditorGUI.DrawRect(new Rect(r.x - t, r.y - t, r.width + (t * 2f), t), HighlightColor);
            EditorGUI.DrawRect(new Rect(r.x - t, r.yMax, r.width + (t * 2f), t), HighlightColor);
            EditorGUI.DrawRect(new Rect(r.x - t, r.y, t, r.height), HighlightColor);
            EditorGUI.DrawRect(new Rect(r.xMax, r.y, t, r.height), HighlightColor);
        }

        private static GUIStyle LabelStyle
        {
            get
            {
                if (_labelStyle == null)
                {
                    _labelStyle = new GUIStyle(EditorStyles.whiteLabel)
                    {
                        alignment = TextAnchor.MiddleLeft,
                        padding = new RectOffset(0, 0, 0, 0),
                        margin = new RectOffset(0, 0, 0, 0),
                    };
                }

                return _labelStyle;
            }
        }

        private static bool DrawScrollbars(Rect area, Rect content, Vector2 paneSize, int textureWidth, int textureHeight, TextureComparisonViewportState state)
        {
            float zoom = state.GetEffectiveZoom(textureWidth, textureHeight, paneSize.x, paneSize.y);
            Vector2 center = state.GetClampedCenter(textureWidth, textureHeight, paneSize.x, paneSize.y, zoom);
            float visibleWidth = Mathf.Min(textureWidth, paneSize.x / zoom);
            float visibleHeight = Mathf.Min(textureHeight, paneSize.y / zoom);

            Rect horizontalRect = new Rect(content.x, content.yMax, content.width, ScrollbarSize);
            Rect verticalRect = new Rect(content.xMax, content.y, ScrollbarSize, content.height);
            float left = GUI.HorizontalScrollbar(horizontalRect, center.x - (visibleWidth / 2f), visibleWidth, 0f, textureWidth);

            // 垂直スクロールバーは上が 0。画像座標は下が 0 なので反転する。
            float topFromTop = textureHeight - (center.y + (visibleHeight / 2f));
            float top = GUI.VerticalScrollbar(verticalRect, topFromTop, visibleHeight, 0f, textureHeight);

            Vector2 newCenter = new Vector2(left + (visibleWidth / 2f), textureHeight - top - (visibleHeight / 2f));
            if ((newCenter - center).sqrMagnitude < 1e-6f)
            {
                return false;
            }

            state.CenterOn(newCenter, textureWidth, textureHeight, paneSize.x, paneSize.y);
            return true;
        }

        private static bool HandleInput(Rect content, Rect firstPane, Rect secondPane, Vector2 paneSize, int textureWidth, int textureHeight, TextureComparisonViewportState state, float pixelsPerPoint)
        {
            Event current = Event.current;
            if (!content.Contains(current.mousePosition) && current.type != EventType.KeyDown)
            {
                return false;
            }

            switch (current.type)
            {
                case EventType.MouseDrag when current.button == 0 || current.button == 2:
                    state.PanByPixels(current.delta * pixelsPerPoint, textureWidth, textureHeight, paneSize.x, paneSize.y);
                    current.Use();
                    return true;

                case EventType.ScrollWheel:
                    Rect pane = secondPane.Contains(current.mousePosition) && state.Layout == PreviewLayout.SideBySide ? secondPane : firstPane;
                    Vector2 cursor = (current.mousePosition - pane.position) * pixelsPerPoint;
                    float zoom = state.GetEffectiveZoom(textureWidth, textureHeight, paneSize.x, paneSize.y);
                    float next = TextureComparisonViewportState.StepZoom(zoom, current.delta.y < 0 ? 1 : -1);
                    state.ZoomAt(next, cursor, textureWidth, textureHeight, paneSize.x, paneSize.y);
                    current.Use();
                    return true;

                case EventType.KeyDown when current.keyCode == KeyCode.Space:
                    state.IsShowingB = !state.IsShowingB;
                    current.Use();
                    return true;

                default:
                    return false;
            }
        }
    }
}
