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
        public void ToggleNext_TwoPanes_FromSideBySide_ShowsB_ThenAlternates()
        {
            TextureComparisonViewportState state = new TextureComparisonViewportState();
            Assert.AreEqual(PreviewLayout.SideBySide, state.Layout, "既定は並べる表示");

            state.ToggleNext(2);
            Assert.AreEqual(PreviewLayout.Toggle, state.Layout, "並べる表示では切り替えが見えないため 1 枚表示にする");
            Assert.AreEqual(1, state.ShownPane, "B を表示");

            state.ToggleNext(2);
            Assert.AreEqual(0, state.ShownPane, "1 枚表示では A と B を入れ替える");
            state.ToggleNext(2);
            Assert.AreEqual(1, state.ShownPane);
            Assert.AreEqual(PreviewLayout.Toggle, state.Layout);
        }

        [TestCase(1)]
        [TestCase(2)]
        [TestCase(3)]
        public void ComputePaneRects_SplitsEquallyWithGaps(int count)
        {
            Rect content = new Rect(10f, 20f, 902f, 300f);
            Rect[] panes = TextureComparisonView.ComputePaneRects(content, count, 1f);

            Assert.AreEqual(count, panes.Length);
            Assert.AreEqual(content.x, panes[0].x, 1f, "左端から並べる");
            for (int i = 0; i < count; i++)
            {
                Assert.AreEqual(panes[0].width, panes[i].width, 1f, "幅は等しい（物理ピクセルにそろえる分の 1 以内）");
                Assert.AreEqual(content.height, panes[i].height, 1f);
                if (i > 0)
                {
                    Assert.Greater(panes[i].x, panes[i - 1].xMax, "ペインの間に隙間がある（重ならない）");
                }
            }

            Assert.LessOrEqual(panes[count - 1].xMax, content.xMax + 1f, "表示領域からはみ出さない");
        }

        [TestCase(327f, 556f, 4f, TestName = "3 枚並べの狭いペインでは 4 倍")]
        [TestCase(634f, 824f, 7f, TestName = "3 枚並べのペインでは 7 倍")]
        [TestCase(950f, 824f, 10f, TestName = "2 枚並べのペインでは 10 倍")]
        public void GetZoomToFillRegion_LargestIntegerZoomThatFits(float paneWidth, float paneHeight, float expected)
        {
            // 64 ピクセル四方の範囲に余白 1.25 倍（80 ピクセル）を付けて、ペインに収まる最大の整数倍。
            float zoom = TextureComparisonViewportState.GetZoomToFillRegion(new Vector2(64f, 64f), paneWidth, paneHeight);
            Assert.AreEqual(expected, zoom);
            Assert.LessOrEqual(64f * 1.25f * zoom, Mathf.Min(paneWidth, paneHeight), "余白付きの枠がペインに収まる");
            Assert.Greater(64f * 1.25f * (zoom + 1f), Mathf.Min(paneWidth, paneHeight), "1 段上の整数倍では収まらない（画面いっぱい）");
        }

        [Test]
        public void GetZoomToFillRegion_NarrowOrHugePane()
        {
            // 1 倍でも収まらない場合は、整数にそろえずに縮小する。
            float tiny = TextureComparisonViewportState.GetZoomToFillRegion(new Vector2(64f, 64f), 60f, 600f);
            Assert.Less(tiny, 1f);
            Assert.LessOrEqual(64f * tiny, 60f);

            // 非常に広いペインでも、倍率の段階の最大（3200%）を超えない。
            float huge = TextureComparisonViewportState.GetZoomToFillRegion(new Vector2(8f, 8f), 4000f, 4000f);
            Assert.AreEqual(TextureComparisonViewportState.ZoomSteps[TextureComparisonViewportState.ZoomSteps.Length - 1], huge);
        }

        [TestCase(0, 0, TestName = "左下の角の枠")]
        [TestCase(960, 960, TestName = "右上の角の枠")]
        [TestCase(0, 480, TestName = "左端の枠")]
        [TestCase(480, 480, TestName = "中央の枠")]
        public void WorstTile_FitsInPane_AndPaneIsFilledWithImage(int tileX, int tileY)
        {
            // 「最も劣化した場所へ」と同じ手順: 画面いっぱいの倍率にして、枠の中心へ移動する。
            const int size = 1024;
            const float paneWidth = 634f;
            const float paneHeight = 824f;
            RectInt tile = new RectInt(tileX, tileY, 64, 64);
            TextureComparisonViewportState state = new TextureComparisonViewportState();
            state.SetFit(size, size);
            float zoom = TextureComparisonViewportState.GetZoomToFillRegion(tile.size, paneWidth, paneHeight);
            state.SetFixedZoom(zoom, size, size, paneWidth, paneHeight);
            state.CenterOn(tile.center, size, size, paneWidth, paneHeight);

            RectInt visible = state.GetVisibleTexelRange(size, size, paneWidth, paneHeight);
            Assert.LessOrEqual(visible.xMin, tile.xMin, "枠の左端が画面に収まる");
            Assert.GreaterOrEqual(visible.xMax, tile.xMax, "枠の右端が画面に収まる");
            Assert.LessOrEqual(visible.yMin, tile.yMin, "枠の下端が画面に収まる");
            Assert.GreaterOrEqual(visible.yMax, tile.yMax, "枠の上端が画面に収まる");

            Rect image = state.GetImageRect(size, size, paneWidth, paneHeight);
            Assert.LessOrEqual(image.xMin, 0f, "画面の左端まで画像で埋まる");
            Assert.GreaterOrEqual(image.xMax, paneWidth, "画面の右端まで画像で埋まる");
            Assert.LessOrEqual(image.yMin, 0f, "画面の上端まで画像で埋まる");
            Assert.GreaterOrEqual(image.yMax, paneHeight, "画面の下端まで画像で埋まる");
        }

        [Test]
        public void ToggleNext_ThreePanes_CyclesAToBToC()
        {
            TextureComparisonViewportState state = new TextureComparisonViewportState();
            state.ToggleNext(3);
            Assert.AreEqual(1, state.ShownPane, "並べる表示から押すと B");
            state.ToggleNext(3);
            Assert.AreEqual(2, state.ShownPane, "次は C");
            state.ToggleNext(3);
            Assert.AreEqual(0, state.ShownPane, "C の次は A に戻る");

            state.ShownPane = 2;
            state.ClampShownPane(2);
            Assert.AreEqual(1, state.ShownPane, "3 枚から 2 枚に減ったら範囲内に収める");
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

            // 右下へドラッグすると画像が右下へ動き、画像の左上が見える。端で止まる（画面は常に画像で埋まる）。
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
