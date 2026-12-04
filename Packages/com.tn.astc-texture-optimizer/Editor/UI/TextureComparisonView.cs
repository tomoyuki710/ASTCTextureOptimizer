using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 比較ペインの描画と入力（IMGUI、仕様第9.2節(2)(3)）。2 枚または 3 枚のペインは同じ ViewportState と同じペイン寸法を使う。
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

        private static readonly string[] PaneLetters = { "A", "B", "C" };

        /// <summary>
        /// ペインを描く。並べる表示（SideBySide）では全ペインを横に等分して並べ、1 枚表示（Toggle）では表示中の 1 枚だけを描く。
        /// 全ペインで同じ ViewportState と同じペイン寸法を使うので、拡大・移動は連動する。
        /// </summary>
        /// <param name="textures">ペインごとの表示用の画像（2 枚または 3 枚）。</param>
        /// <param name="labels">ペインごとの名前。</param>
        /// <param name="highlight">枠で示す範囲（画像座標。左下が原点）。null なら枠を描かない。</param>
        /// <returns>表示状態を変えた（再描画が必要）なら true。</returns>
        public bool Draw(Rect area, IReadOnlyList<PreviewTexture> textures, IReadOnlyList<string> labels, int textureWidth, int textureHeight, TextureComparisonViewportState state, RectInt? highlight = null)
        {
            _highlight = highlight;
            float pixelsPerPoint = EditorGUIUtility.pixelsPerPoint;
            LastPixelsPerPoint = pixelsPerPoint;

            int paneCount = textures.Count;
            state.ClampShownPane(paneCount);
            Rect content = new Rect(area.x, area.y, area.width - ScrollbarSize, area.height - ScrollbarSize);
            bool isSideBySide = state.Layout == PreviewLayout.SideBySide;
            Rect[] panes = ComputePaneRects(content, isSideBySide ? paneCount : 1, pixelsPerPoint);

            // 全ペインを同じ寸法にする（端数で 1 ピクセルずれないよう、最も小さいものに合わせる）。
            Vector2 paneSize = PixelGrid.PaneSizeInPixels(panes[0], pixelsPerPoint);
            for (int i = 1; i < panes.Length; i++)
            {
                paneSize = Vector2.Min(paneSize, PixelGrid.PaneSizeInPixels(panes[i], pixelsPerPoint));
            }

            // Layout イベントでは GUILayoutUtility.GetRect が仮の大きさ（最大値）を返すので、ペインの寸法を記録せず、表示状態も変えない。
            // 記録すると、直後のクリックで呼ばれるボタンの処理（「最も劣化した場所へ」「100%」など）が仮の寸法で倍率や位置を計算してしまう。
            bool isLayout = Event.current.type == EventType.Layout;
            if (!isLayout)
            {
                LastPaneSizeInPixels = paneSize;
            }

            if (isSideBySide)
            {
                for (int i = 0; i < panes.Length; i++)
                {
                    DrawPane(panes[i], paneSize, textures[i], labels[i], textureWidth, textureHeight, state, pixelsPerPoint, _highlight);
                }
            }
            else
            {
                int shown = state.ShownPane;
                DrawPane(panes[0], paneSize, textures[shown], $"{PaneLetters[shown]}: {labels[shown]}", textureWidth, textureHeight, state, pixelsPerPoint, _highlight);
            }

            bool isChanged = DrawScrollbars(area, content, paneSize, textureWidth, textureHeight, state, !isLayout);
            isChanged |= HandleInput(content, panes, paneCount, paneSize, textureWidth, textureHeight, state, pixelsPerPoint);
            return isChanged;
        }

        /// <summary>
        /// 表示領域を、隙間（<see cref="PaneGap"/>）を挟んで横に <paramref name="count"/> 等分したペインの矩形（GUI point、物理ピクセルの境界にそろえる）。
        /// </summary>
        public static Rect[] ComputePaneRects(Rect content, int count, float pixelsPerPoint)
        {
            int panes = Mathf.Max(1, count);
            float width = (content.width - (PaneGap * (panes - 1))) / panes;
            Rect[] rects = new Rect[panes];
            for (int i = 0; i < panes; i++)
            {
                float x = content.x + ((width + PaneGap) * i);
                rects[i] = PixelGrid.SnapPane(new Rect(x, content.y, width, content.height), pixelsPerPoint);
            }

            return rects;
        }

        private static void DrawPane(Rect pane, Vector2 paneSize, PreviewTexture texture, string label, int textureWidth, int textureHeight, TextureComparisonViewportState state, float pixelsPerPoint, RectInt? highlight)
        {
            EditorGUI.DrawRect(pane, new Color(0.16f, 0.16f, 0.16f));
            if (texture != null)
            {
                Rect imagePixels = state.GetImageRect(textureWidth, textureHeight, paneSize.x, paneSize.y);
                GUI.BeginClip(new Rect(pane.x, pane.y, paneSize.x / pixelsPerPoint, paneSize.y / pixelsPerPoint));
                DrawTiles(texture, imagePixels, paneSize, textureWidth, textureHeight, pixelsPerPoint);
                if (highlight.HasValue)
                {
                    DrawHighlight(imagePixels, highlight.Value, textureWidth, pixelsPerPoint, paneSize / pixelsPerPoint);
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
        /// 画像のうち、1 枚のタイル（画像座標。左下が原点）を描く矩形（ペイン内の物理ピクセル。左上が原点）。
        /// 画像の外周の辺は、画像全体の矩形の辺をそのまま使う（タイルが 1 枚なら画像全体の矩形と同じになる）。
        /// タイルどうしの境目の辺は、物理ピクセルの境界にそろえる（隣のタイルと同じ値になり、隙間も重なりも出ない）。
        /// </summary>
        /// <param name="imagePixels">画像全体を描く矩形（ペイン内の物理ピクセル）。</param>
        public static Rect GetTileRect(Rect imagePixels, RectInt tile, int textureWidth, int textureHeight)
        {
            bool isWholeWidth = tile.xMin <= 0 && tile.xMax >= textureWidth;
            bool isWholeHeight = tile.yMin <= 0 && tile.yMax >= textureHeight;
            if (isWholeWidth && isWholeHeight)
            {
                return imagePixels;
            }

            float xMin = GetTileEdge(imagePixels.xMin, imagePixels.xMax, tile.xMin, textureWidth);
            float xMax = GetTileEdge(imagePixels.xMin, imagePixels.xMax, tile.xMax, textureWidth);

            // 画像座標は下が 0、描画の座標は上が 0 なので、上下を反転する。
            float yMin = GetTileEdge(imagePixels.yMin, imagePixels.yMax, textureHeight - tile.yMax, textureHeight);
            float yMax = GetTileEdge(imagePixels.yMin, imagePixels.yMax, textureHeight - tile.yMin, textureHeight);
            return Rect.MinMaxRect(xMin, yMin, xMax, yMax);
        }

        /// <param name="position">画像の端（左または上）からの画素の数。</param>
        private static float GetTileEdge(float imageMin, float imageMax, int position, int textureSize)
        {
            if (position <= 0)
            {
                return imageMin;
            }

            if (position >= textureSize)
            {
                return imageMax;
            }

            return Mathf.Round(imageMin + ((imageMax - imageMin) * position / textureSize));
        }

        private static void DrawTiles(PreviewTexture texture, Rect imagePixels, Vector2 paneSize, int textureWidth, int textureHeight, float pixelsPerPoint)
        {
            Rect paneRect = new Rect(0f, 0f, paneSize.x, paneSize.y);
            foreach (PreviewTexture.Tile tile in texture.Tiles)
            {
                Rect tilePixels = GetTileRect(imagePixels, tile.Rect, textureWidth, textureHeight);
                if (tilePixels.Overlaps(paneRect))
                {
                    GUI.DrawTexture(PixelGrid.PixelsToPoints(tilePixels, pixelsPerPoint), tile.Texture, ScaleMode.StretchToFill, false);
                }
            }
        }

        /// <summary>
        /// 画像座標（左下が原点）の範囲を、ペイン内（クリップ済み、左上が原点）に枠で描く。
        /// 線は範囲の外側に描くが、ペインの端に接するときはペインの内側に寄せる（外側に描くと切れて見えなくなるため）。
        /// </summary>
        /// <param name="clipSize">ペインの大きさ（GUI point）。</param>
        private static void DrawHighlight(Rect imagePixels, RectInt tile, int textureWidth, float pixelsPerPoint, Vector2 clipSize)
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

            // 各辺の線の位置。辺がペインの端にちょうど接しているときだけ、線をペインの内側（範囲の内側）に寄せる。
            // 辺がペインの外にあるとき（ドラッグで動かしたときなど）は寄せない（線は切れて見えないのが正しい）。
            float left = IsOnEdge(r.xMin, 0f) ? 0f : r.xMin - t;
            float top = IsOnEdge(r.yMin, 0f) ? 0f : r.yMin - t;
            float right = IsOnEdge(r.xMax, clipSize.x) ? clipSize.x - t : r.xMax;
            float bottom = IsOnEdge(r.yMax, clipSize.y) ? clipSize.y - t : r.yMax;
            float width = right + t - left;
            float height = bottom + t - top;

            EditorGUI.DrawRect(new Rect(left, top, width, t), HighlightColor);
            EditorGUI.DrawRect(new Rect(left, bottom, width, t), HighlightColor);
            EditorGUI.DrawRect(new Rect(left, top, t, height), HighlightColor);
            EditorGUI.DrawRect(new Rect(right, top, t, height), HighlightColor);
        }

        /// <summary>範囲の辺（GUI point）がペインの端に接しているか（線を外側に描くと切れる位置にあるか）。</summary>
        private static bool IsOnEdge(float edge, float paneEdge)
        {
            return Mathf.Abs(edge - paneEdge) < HighlightThickness;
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

        /// <param name="canChangeState">false なら描くだけで、表示位置は変えない（Layout イベントの仮の寸法で位置を変えないため）。</param>
        private static bool DrawScrollbars(Rect area, Rect content, Vector2 paneSize, int textureWidth, int textureHeight, TextureComparisonViewportState state, bool canChangeState)
        {
            float zoom = state.GetEffectiveZoom(textureWidth, textureHeight, paneSize.x, paneSize.y);
            Vector2 center = state.GetClampedCenter(textureWidth, textureHeight, paneSize.x, paneSize.y, zoom);
            float visibleWidth = paneSize.x / zoom;
            float visibleHeight = paneSize.y / zoom;

            // スクロールの範囲は、表示中心として許す範囲（GetCenterRange）に合わせる。合わせないと、スクロールバーが位置を引き戻す。
            TextureComparisonViewportState.GetCenterRange(textureWidth, visibleWidth, out float minX, out float maxX);
            TextureComparisonViewportState.GetCenterRange(textureHeight, visibleHeight, out float minY, out float maxY);

            Rect horizontalRect = new Rect(content.x, content.yMax, content.width, ScrollbarSize);
            Rect verticalRect = new Rect(content.xMax, content.y, ScrollbarSize, content.height);
            float halfWidth = visibleWidth / 2f;
            float left = GUI.HorizontalScrollbar(horizontalRect, center.x - halfWidth, visibleWidth, minX - halfWidth, maxX + halfWidth);

            // 垂直スクロールバーは上が 0。画像座標は下が 0 なので反転する（上端からの距離 = textureHeight − 表示の上端）。
            float halfHeight = visibleHeight / 2f;
            float topFromTop = textureHeight - (center.y + halfHeight);
            float top = GUI.VerticalScrollbar(verticalRect, topFromTop, visibleHeight, textureHeight - maxY - halfHeight, textureHeight - minY + halfHeight);

            Vector2 newCenter = new Vector2(left + halfWidth, textureHeight - top - halfHeight);
            bool isUnchanged = (newCenter - center).sqrMagnitude < 1e-6f;
            if (isUnchanged || !canChangeState)
            {
                return false;
            }

            state.CenterOn(newCenter, textureWidth, textureHeight, paneSize.x, paneSize.y);
            return true;
        }

        private static bool HandleInput(Rect content, Rect[] panes, int paneCount, Vector2 paneSize, int textureWidth, int textureHeight, TextureComparisonViewportState state, float pixelsPerPoint)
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
                    // カーソルのあるペインを基準に拡大する（どのペインでも同じ画像座標が基準になる）。
                    Rect pane = panes[0];
                    foreach (Rect candidate in panes)
                    {
                        if (candidate.Contains(current.mousePosition))
                        {
                            pane = candidate;
                        }
                    }

                    Vector2 cursor = (current.mousePosition - pane.position) * pixelsPerPoint;
                    float zoom = state.GetEffectiveZoom(textureWidth, textureHeight, paneSize.x, paneSize.y);
                    float next = TextureComparisonViewportState.StepZoom(zoom, current.delta.y < 0 ? 1 : -1);
                    state.ZoomAt(next, cursor, textureWidth, textureHeight, paneSize.x, paneSize.y);
                    current.Use();
                    return true;

                case EventType.KeyDown when current.keyCode == KeyCode.Space:
                    state.ToggleNext(paneCount);
                    current.Use();
                    return true;

                default:
                    return false;
            }
        }
    }
}
