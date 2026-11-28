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
        public PreviewZoomMode ZoomMode = PreviewZoomMode.Fit;

        /// <summary>Fixed のときの倍率（1 テクセルあたりの物理ピクセル数）。</summary>
        public float Zoom = 1f;

        /// <summary>ペイン中央に表示する画像座標。</summary>
        public Vector2 Center;

        public PreviewFilter Filter = PreviewFilter.Point;
        public PreviewChannel Channel = PreviewChannel.Rgb;
        public PreviewBackground Background = PreviewBackground.Checker;
        public PreviewLayout Layout = PreviewLayout.SideBySide;

        /// <summary>Toggle 表示で B を表示中か。</summary>
        public bool IsShowingB;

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
        /// A/B の切り替え（ボタンと Space キー）。左右に並べた表示では切り替えても見た目が変わらないため、
        /// 1 画面表示（Toggle）に切り替えて B を表示する。1 画面表示では A と B を入れ替える。
        /// </summary>
        public void ToggleAB()
        {
            if (Layout == PreviewLayout.SideBySide)
            {
                Layout = PreviewLayout.Toggle;
                IsShowingB = true;
                return;
            }

            IsShowingB = !IsShowingB;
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
        /// 端のクランプ。画像がペインより大きい軸では端が見切れない範囲に、小さい軸では中央に固定する。
        /// 左右ペインは同じ状態と同じ寸法を使うため、クランプ結果も一致する。
        /// </summary>
        public Vector2 GetClampedCenter(int textureWidth, int textureHeight, float paneWidth, float paneHeight, float zoom)
        {
            return new Vector2(
                ClampAxis(Center.x, textureWidth, paneWidth / zoom),
                ClampAxis(Center.y, textureHeight, paneHeight / zoom));
        }

        private static float ClampAxis(float center, int textureLength, float visibleLength)
        {
            if (visibleLength >= textureLength)
            {
                return textureLength / 2f;
            }

            float half = visibleLength / 2f;
            return Mathf.Clamp(center, half, textureLength - half);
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
