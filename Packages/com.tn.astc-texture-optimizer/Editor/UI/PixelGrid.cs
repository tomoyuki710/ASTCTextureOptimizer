using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// GUI point と物理ピクセルの換算（仕様第9.2節(2)）。pixelsPerPoint は EditorGUIUtility.pixelsPerPoint を毎回渡す。
    /// 例: 2 pixels/point のとき、100% 表示の 2048 テクセル幅は 1024 GUI point になる。
    /// </summary>
    public static class PixelGrid
    {
        /// <summary>GUI point を物理ピクセル境界に丸める。</summary>
        public static float Snap(float points, float pixelsPerPoint)
        {
            return Mathf.Round(points * pixelsPerPoint) / pixelsPerPoint;
        }

        /// <summary>ペインの矩形（GUI point）を物理ピクセル境界に揃える。幅と高さは切り捨て。</summary>
        public static Rect SnapPane(Rect pane, float pixelsPerPoint)
        {
            float x = Snap(pane.x, pixelsPerPoint);
            float y = Snap(pane.y, pixelsPerPoint);
            float width = Mathf.Floor(pane.width * pixelsPerPoint) / pixelsPerPoint;
            float height = Mathf.Floor(pane.height * pixelsPerPoint) / pixelsPerPoint;
            return new Rect(x, y, width, height);
        }

        /// <summary>ペインの大きさ（物理ピクセル）。</summary>
        public static Vector2 PaneSizeInPixels(Rect snappedPane, float pixelsPerPoint)
        {
            return new Vector2(Mathf.Round(snappedPane.width * pixelsPerPoint), Mathf.Round(snappedPane.height * pixelsPerPoint));
        }

        /// <summary>ペイン内の矩形（物理ピクセル）を、ペイン内の GUI point の矩形に変換する。</summary>
        public static Rect PixelsToPoints(Rect pixels, float pixelsPerPoint)
        {
            return new Rect(pixels.x / pixelsPerPoint, pixels.y / pixelsPerPoint, pixels.width / pixelsPerPoint, pixels.height / pixelsPerPoint);
        }

        /// <summary>ペイン内の GUI point の位置を物理ピクセルに変換する。</summary>
        public static Vector2 PointsToPixels(Vector2 points, float pixelsPerPoint)
        {
            return points * pixelsPerPoint;
        }
    }
}
