using System;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 比較ビューの左右ペインに共通の表示状態と座標計算（仕様第9.2節(2)(3)）。描画には依存しない。
    /// 画像座標: 選択 mip のテクセル単位。x は右、y は上（左下が原点）。
    /// ペイン座標: ペイン左上が原点の物理ピクセル。x は右、y は下。
    /// </summary>
    [Serializable]
    public sealed class TextureComparisonViewportState
    {
        public static readonly float[] ZoomSteps = { 0.125f, 0.25f, 0.5f, 1f, 2f, 4f, 8f, 16f, 32f };

        public int MipLevel;

        /// <summary>HDR の素材だけ: 表示に掛ける露出（EV）。</summary>
        public int Exposure;
        public PreviewZoomMode ZoomMode = PreviewZoomMode.Fit;

        /// <summary>Fixed のときの倍率（1 テクセルあたりの物理ピクセル数）。</summary>
        public float Zoom = 1f;

        /// <summary>ペイン中央に表示する画像座標。</summary>
        public Vector2 Center;

        public PreviewFilter Filter = PreviewFilter.Point;
        public PreviewChannel Channel = PreviewChannel.Rgb;
        public PreviewBackground Background = PreviewBackground.Checker;
        public PreviewLayout Layout = PreviewLayout.SideBySide;

        /// <summary>1 枚表示（Toggle）で表示中のペインの番号（0 = A、1 = B、2 = C）。</summary>
        public int ShownPane;

        public bool IsHeatmapVisible;

        /// <summary>実際に使う倍率。Fit は両ペイン共通の倍率で全体を収める。</summary>
        public float GetEffectiveZoom(int textureWidth, int textureHeight, float paneWidth, float paneHeight)
        {
            if (ZoomMode == PreviewZoomMode.Fixed)
            {
                return Zoom;
            }

            float fit = Math.Min(paneWidth / textureWidth, paneHeight / textureHeight);
            return fit > 0f ? fit : 1f;
        }

        /// <summary>整数倍率（100%、200% など）か。整数倍率では描画位置を物理ピクセル境界に揃える。</summary>
        public static bool IsIntegerZoom(float zoom)
        {
            return zoom >= 1f && Math.Abs(zoom - Mathf.Round(zoom)) < 1e-4f;
        }

        /// <summary>ペイン内での画像の描画矩形（物理ピクセル）。</summary>
        public Rect GetImageRect(int textureWidth, int textureHeight, float paneWidth, float paneHeight)
        {
            float zoom = GetEffectiveZoom(textureWidth, textureHeight, paneWidth, paneHeight);
            Vector2 center = GetClampedCenter(textureWidth, textureHeight, paneWidth, paneHeight, zoom);
            float left = (paneWidth / 2f) - (center.x * zoom);
            float top = (paneHeight / 2f) - ((textureHeight - center.y) * zoom);
            if (IsIntegerZoom(zoom))
            {
                left = Mathf.Round(left);
                top = Mathf.Round(top);
            }

            return new Rect(left, top, textureWidth * zoom, textureHeight * zoom);
        }

        /// <summary>表示中の画像座標の範囲（テクセル、画像外は切り詰め）。</summary>
        public RectInt GetVisibleTexelRange(int textureWidth, int textureHeight, float paneWidth, float paneHeight)
        {
            Rect image = GetImageRect(textureWidth, textureHeight, paneWidth, paneHeight);
            float zoom = image.width / textureWidth;
            int xMin = Mathf.Clamp(Mathf.FloorToInt(-image.x / zoom), 0, textureWidth);
            int xMax = Mathf.Clamp(Mathf.CeilToInt((paneWidth - image.x) / zoom), 0, textureWidth);
            int yMax = Mathf.Clamp(textureHeight - Mathf.FloorToInt(-image.y / zoom), 0, textureHeight);
            int yMin = Mathf.Clamp(textureHeight - Mathf.CeilToInt((paneHeight - image.y) / zoom), 0, textureHeight);
            return new RectInt(xMin, yMin, xMax - xMin, yMax - yMin);
        }

        /// <summary>ペイン座標を画像座標に変換する。</summary>
        public Vector2 PaneToImage(Vector2 panePoint, int textureWidth, int textureHeight, float paneWidth, float paneHeight)
        {
            Rect image = GetImageRect(textureWidth, textureHeight, paneWidth, paneHeight);
            float zoom = image.width / textureWidth;
            return new Vector2((panePoint.x - image.x) / zoom, textureHeight - ((panePoint.y - image.y) / zoom));
        }

        /// <summary>ドラッグ量（物理ピクセル）だけ表示をずらす。</summary>
        public void PanByPixels(Vector2 delta, int textureWidth, int textureHeight, float paneWidth, float paneHeight)
        {
            float zoom = GetEffectiveZoom(textureWidth, textureHeight, paneWidth, paneHeight);
            FreezeFitZoom(zoom);
            Center = new Vector2(Center.x - (delta.x / zoom), Center.y + (delta.y / zoom));
            Center = GetClampedCenter(textureWidth, textureHeight, paneWidth, paneHeight, zoom);
        }

        /// <summary>カーソル位置の画像座標を保ったまま倍率を変える。</summary>
        public void ZoomAt(float newZoom, Vector2 cursor, int textureWidth, int textureHeight, float paneWidth, float paneHeight)
        {
            Vector2 anchor = PaneToImage(cursor, textureWidth, textureHeight, paneWidth, paneHeight);
            ZoomMode = PreviewZoomMode.Fixed;
            Zoom = newZoom;
            float offsetX = (cursor.x - (paneWidth / 2f)) / newZoom;
            float offsetY = (cursor.y - (paneHeight / 2f)) / newZoom;
            Center = new Vector2(anchor.x - offsetX, anchor.y + offsetY);
            Center = GetClampedCenter(textureWidth, textureHeight, paneWidth, paneHeight, newZoom);
        }

        /// <summary>表示中心を保ったまま倍率を固定する（100% ボタン等）。</summary>
        public void SetFixedZoom(float zoom, int textureWidth, int textureHeight, float paneWidth, float paneHeight)
        {
            ZoomMode = PreviewZoomMode.Fixed;
            Zoom = zoom;
            Center = GetClampedCenter(textureWidth, textureHeight, paneWidth, paneHeight, zoom);
        }

        /// <summary>
        /// 表示の切り替え（ボタンと Space キー）。並べた表示では切り替えても見た目が変わらないため、
        /// 1 枚表示（Toggle）に切り替えて B を表示する。1 枚表示では次のペインへ順に回す（2 枚: A ⇔ B、3 枚: A → B → C → A）。
        /// </summary>
        public void ToggleNext(int paneCount)
        {
            int count = Math.Max(1, paneCount);
            if (Layout == PreviewLayout.SideBySide)
            {
                Layout = PreviewLayout.Toggle;
                ShownPane = Math.Min(1, count - 1);
                return;
            }

            ShownPane = (ShownPane + 1) % count;
        }

        /// <summary>
        /// ある範囲を枠で示すときの倍率: 範囲に余白（<paramref name="margin"/> 倍）を付けてペインに収まる最大の倍率
        /// （枠が画面いっぱいになる。2026-11-28 のユーザー判断）。1 倍以上なら、くっきり表示できるよう整数倍に切り捨てる。
        /// 上限は <see cref="ZoomSteps"/> の最大。今の倍率には依らない。
        /// </summary>
        public static float GetZoomToFillRegion(Vector2 regionSize, float paneWidth, float paneHeight, float margin = 1.25f)
        {
            float fit = Mathf.Min(paneWidth / (regionSize.x * margin), paneHeight / (regionSize.y * margin));
            float zoom = Mathf.Min(fit, ZoomSteps[ZoomSteps.Length - 1]);
            return zoom >= 1f ? Mathf.Floor(zoom) : zoom;
        }

        /// <summary>枚数が減ったときなどに、表示中のペインの番号を範囲内に収める。</summary>
        public void ClampShownPane(int paneCount)
        {
            ShownPane = Math.Max(0, Math.Min(ShownPane, Math.Max(1, paneCount) - 1));
        }

        public void SetFit(int textureWidth, int textureHeight)
        {
            ZoomMode = PreviewZoomMode.Fit;
            Center = new Vector2(textureWidth / 2f, textureHeight / 2f);
        }

        /// <summary>指定した画像座標を中央に表示する（最悪タイルへのジャンプ等）。</summary>
        public void CenterOn(Vector2 imagePoint, int textureWidth, int textureHeight, float paneWidth, float paneHeight)
        {
            float zoom = GetEffectiveZoom(textureWidth, textureHeight, paneWidth, paneHeight);
            FreezeFitZoom(zoom);
            Center = imagePoint;
            Center = GetClampedCenter(textureWidth, textureHeight, paneWidth, paneHeight, zoom);
        }

        /// <summary>mip を変えるとき、同じ場所を表示し続けるよう中心をスケールする。倍率（テクセルあたりの物理ピクセル）は保つ。</summary>
        public void ChangeMip(int newMipLevel)
        {
            float scale = Mathf.Pow(2f, MipLevel - newMipLevel);
            Center *= scale;
            MipLevel = newMipLevel;
        }

        /// <summary>次の段階の倍率（direction: +1 で拡大、-1 で縮小）。</summary>
        public static float StepZoom(float current, int direction)
        {
            if (direction > 0)
            {
                foreach (float step in ZoomSteps)
                {
                    if (step > current + 1e-4f)
                    {
                        return step;
                    }
                }

                return ZoomSteps[ZoomSteps.Length - 1];
            }

            for (int i = ZoomSteps.Length - 1; i >= 0; i--)
            {
                if (ZoomSteps[i] < current - 1e-4f)
                {
                    return ZoomSteps[i];
                }
            }

            return ZoomSteps[0];
        }

        /// <summary>
        /// 表示中心のクランプ。左右ペインは同じ状態と同じ寸法を使うため、クランプ結果も一致する。範囲は <see cref="GetCenterRange"/>。
        /// </summary>
        public Vector2 GetClampedCenter(int textureWidth, int textureHeight, float paneWidth, float paneHeight, float zoom)
        {
            return new Vector2(
                ClampAxis(Center.x, textureWidth, paneWidth / zoom),
                ClampAxis(Center.y, textureHeight, paneHeight / zoom));
        }

        /// <summary>
        /// 1 軸の表示中心（画像座標）として許す範囲。画面を常に画像で埋める（2026-11-28 のユーザー判断）:
        /// 画像のほうが大きい軸では、画像の端がペインの端より内側に来ない範囲。画像がペインに収まる軸では中央に固定する。
        /// そのため、画像の端の近くで縮小すると、画像の端がペインの端にそろうよう表示位置が動く。
        /// </summary>
        public static void GetCenterRange(int textureLength, float visibleLength, out float min, out float max)
        {
            if (visibleLength >= textureLength)
            {
                min = textureLength / 2f;
                max = min;
                return;
            }

            float half = visibleLength / 2f;
            min = half;
            max = textureLength - half;
        }

        private static float ClampAxis(float center, int textureLength, float visibleLength)
        {
            GetCenterRange(textureLength, visibleLength, out float min, out float max);
            return Mathf.Clamp(center, min, max);
        }

        private void FreezeFitZoom(float zoom)
        {
            if (ZoomMode == PreviewZoomMode.Fit)
            {
                ZoomMode = PreviewZoomMode.Fixed;
                Zoom = zoom;
            }
        }
    }
}
