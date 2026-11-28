using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEngine;

namespace AstcOptimizerDev.Tests
{
    public class TextureComparisonViewportTests
    {
        private const float PaneWidth = 400f;
        private const float PaneHeight = 300f;

        [Test]
        public void ToggleAB_FromSideBySide_SwitchesToSinglePaneShowingB_ThenAlternates()
        {
            TextureComparisonViewportState state = new TextureComparisonViewportState();
            Assert.AreEqual(PreviewLayout.SideBySide, state.Layout, "既定は左右に並べる表示");

            state.ToggleAB();
            Assert.AreEqual(PreviewLayout.Toggle, state.Layout, "左右表示では切り替えが見えないため 1 画面表示にする");
            Assert.IsTrue(state.IsShowingB);

            state.ToggleAB();
            Assert.IsFalse(state.IsShowingB, "1 画面表示では A と B を入れ替える");
            state.ToggleAB();
            Assert.IsTrue(state.IsShowingB);
            Assert.AreEqual(PreviewLayout.Toggle, state.Layout);
        }

        [TestCase(1f)]
        [TestCase(1.25f)]
        [TestCase(1.5f)]
        [TestCase(2f)]
        public void Zoom100_OneTexelIsOnePhysicalPixel(float pixelsPerPoint)
        {
            TextureComparisonViewportState state = new TextureComparisonViewportState();
            state.SetFixedZoom(1f, 2048, 2048, PaneWidth, PaneHeight);
            Rect pixels = state.GetImageRect(2048, 2048, PaneWidth, PaneHeight);
            Assert.AreEqual(2048f, pixels.width, 1e-3f);

            Rect points = PixelGrid.PixelsToPoints(pixels, pixelsPerPoint);
            Assert.AreEqual(2048f / pixelsPerPoint, points.width, 1e-3f, "100% の描画幅は texture.width / pixelsPerPoint GUI point");
        }

        [TestCase(1f)]
        [TestCase(2f)]
        [TestCase(4f)]
        [TestCase(8f)]
        public void IntegerZoom_AlignedToPhysicalPixels(float zoom)
        {
            TextureComparisonViewportState state = new TextureComparisonViewportState { Center = new Vector2(1000.37f, 777.61f) };
            state.SetFixedZoom(zoom, 2048, 2048, PaneWidth, PaneHeight);
            Rect pixels = state.GetImageRect(2048, 2048, PaneWidth, PaneHeight);
            Assert.AreEqual(Mathf.Round(pixels.x), pixels.x, 1e-4f);
            Assert.AreEqual(Mathf.Round(pixels.y), pixels.y, 1e-4f);
            Assert.AreEqual(2048f * zoom, pixels.width, 1e-3f, "200% は 1 テクセル = 2x2 物理ピクセル");
        }

        [Test]
        public void Fit_ShowsWholeImageWithCommonZoom()
        {
            TextureComparisonViewportState state = new TextureComparisonViewportState();
            state.SetFit(300, 200);
            float zoom = state.GetEffectiveZoom(300, 200, PaneWidth, PaneHeight);
            Assert.AreEqual(System.Math.Min(PaneWidth / 300f, PaneHeight / 200f), zoom, 1e-5f);

            Rect pixels = state.GetImageRect(300, 200, PaneWidth, PaneHeight);
            Assert.GreaterOrEqual(pixels.x, -1e-3f);
            Assert.GreaterOrEqual(pixels.y, -1e-3f);
            Assert.LessOrEqual(pixels.xMax, PaneWidth + 1e-3f);
            Assert.LessOrEqual(pixels.yMax, PaneHeight + 1e-3f);
        }

        [Test]
        public void ZoomAt_KeepsTexelUnderCursor()
        {
            TextureComparisonViewportState state = new TextureComparisonViewportState { Center = new Vector2(1024f, 1024f) };
            state.SetFixedZoom(1f, 2048, 2048, PaneWidth, PaneHeight);
            Vector2 cursor = new Vector2(120f, 80f);
            Vector2 before = state.PaneToImage(cursor, 2048, 2048, PaneWidth, PaneHeight);

            state.ZoomAt(4f, cursor, 2048, 2048, PaneWidth, PaneHeight);
            Vector2 after = state.PaneToImage(cursor, 2048, 2048, PaneWidth, PaneHeight);

            // 整数倍率では描画位置を物理ピクセルに丸めるため、最大 1 物理ピクセル分（= 1/4 テクセル）ずれうる。
            Assert.AreEqual(before.x, after.x, 0.25f + 1e-3f);
            Assert.AreEqual(before.y, after.y, 0.25f + 1e-3f);
        }

        [Test]
        public void Pan_IsClampedSoImageEdgesStayAtPaneEdges()
        {
            TextureComparisonViewportState state = new TextureComparisonViewportState { Center = new Vector2(1024f, 1024f) };
            state.SetFixedZoom(1f, 2048, 2048, PaneWidth, PaneHeight);
            state.PanByPixels(new Vector2(100000f, 100000f), 2048, 2048, PaneWidth, PaneHeight);

            // 右下へドラッグすると画像が右下へ動き、画像の左上が見える。端で止まる。
            Rect pixels = state.GetImageRect(2048, 2048, PaneWidth, PaneHeight);
            Assert.AreEqual(0f, pixels.x, 1e-3f, "画像の左端がペインの左端で止まる");
            Assert.AreEqual(0f, pixels.y, 1e-3f, "画像の上端がペインの上端で止まる");

            RectInt visible = state.GetVisibleTexelRange(2048, 2048, PaneWidth, PaneHeight);
            Assert.AreEqual(new RectInt(0, 2048 - 300, 400, 300), visible);
        }

        [Test]
        public void SmallerThanPane_IsCentered()
        {
            TextureComparisonViewportState state = new TextureComparisonViewportState { Center = new Vector2(5f, 5f) };
            state.SetFixedZoom(1f, 64, 32, PaneWidth, PaneHeight);
            Rect pixels = state.GetImageRect(64, 32, PaneWidth, PaneHeight);
            Assert.AreEqual((PaneWidth - 64f) / 2f, pixels.x, 1f);
            Assert.AreEqual((PaneHeight - 32f) / 2f, pixels.y, 1f);
        }

        [Test]
        public void SameStateGivesSameRegionForBothPanes()
        {
            // 左右ペインは同じ状態・同じ寸法を使うので、NPOT・非正方形・端のクランプでも同じ領域になる。
            TextureComparisonViewportState state = new TextureComparisonViewportState { Center = new Vector2(299f, 1f) };
            state.SetFixedZoom(2f, 300, 200, PaneWidth, PaneHeight);
            RectInt left = state.GetVisibleTexelRange(300, 200, PaneWidth, PaneHeight);
            RectInt right = state.GetVisibleTexelRange(300, 200, PaneWidth, PaneHeight);
            Assert.AreEqual(left, right);
            Assert.AreEqual(300, left.xMax);
            Assert.AreEqual(0, left.yMin);
        }

        [Test]
        public void ChangeMip_KeepsSameLocation()
        {
            TextureComparisonViewportState state = new TextureComparisonViewportState { Center = new Vector2(800f, 400f), MipLevel = 0 };
            state.ChangeMip(2);
            Assert.AreEqual(new Vector2(200f, 100f), state.Center);
            state.ChangeMip(1);
            Assert.AreEqual(new Vector2(400f, 200f), state.Center);
        }

        [Test]
        public void StepZoom_MovesThroughSteps()
        {
            Assert.AreEqual(2f, TextureComparisonViewportState.StepZoom(1f, 1));
            Assert.AreEqual(0.5f, TextureComparisonViewportState.StepZoom(1f, -1));
            Assert.AreEqual(1f, TextureComparisonViewportState.StepZoom(0.7f, 1), "Fit の中途半端な倍率からも段階に乗る");
            Assert.AreEqual(32f, TextureComparisonViewportState.StepZoom(32f, 1));
        }

        [Test]
        public void PixelGrid_SnapsPaneToPhysicalPixels()
        {
            Rect pane = PixelGrid.SnapPane(new Rect(10.3f, 20.1f, 400.7f, 300.3f), 1.25f);
            Assert.AreEqual(Mathf.Round(pane.x * 1.25f), pane.x * 1.25f, 1e-4f);
            Assert.AreEqual(Mathf.Round(pane.y * 1.25f), pane.y * 1.25f, 1e-4f);
            Assert.AreEqual(Mathf.Round(pane.width * 1.25f), pane.width * 1.25f, 1e-4f);
            Assert.AreEqual(new Vector2(500f, 375f), PixelGrid.PaneSizeInPixels(pane, 1.25f));
        }
    }
}
