using System.Linq;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEngine;

namespace AstcOptimizerDev.Tests
{
    /// <summary>
    /// 比較ウィンドウの表示用の画像を、Texture2D の上限を超えないように分ける処理（面が 4096 以上の Cube）。
    /// </summary>
    public class PreviewTextureTests
    {
        private const float EdgeTolerance = 0.01f;

        [Test]
        public void ComputeTiles_WithinLimit_IsSingleTile()
        {
            // 面が 2048 の Cube（幅 12288）は上限以下なので、今までどおり 1 枚。
            RectInt[] tiles = PreviewTexture.ComputeTiles(12288, 2048, 6, 16384);

            Assert.AreEqual(1, tiles.Length);
            Assert.AreEqual(new RectInt(0, 0, 12288, 2048), tiles[0]);
        }

        [Test]
        public void ComputeTiles_Face4096Cube_SplitsByFace()
        {
            // JTH で失敗した大きさ（面 4096 × 6 = 幅 24576）。
            RectInt[] tiles = PreviewTexture.ComputeTiles(24576, 4096, 6, 16384);

            Assert.AreEqual(6, tiles.Length);
            for (int face = 0; face < 6; face++)
            {
                Assert.AreEqual(new RectInt(face * 4096, 0, 4096, 4096), tiles[face], $"面 {face}");
            }
        }

        [Test]
        public void ComputeTiles_FaceLargerThanLimit_SplitsFaceAndRows()
        {
            // 面幅 8・高さ 8 が上限 4 を超えるので、面の中も、縦も分かれる。
            RectInt[] tiles = PreviewTexture.ComputeTiles(48, 8, 6, 4);

            Assert.AreEqual(24, tiles.Length);
            AssertCoversWithoutOverlap(tiles, 48, 8, 4);
        }

        [Test]
        public void ComputeTiles_SingleFaceWiderThanLimit_SplitsByLimit()
        {
            RectInt[] tiles = PreviewTexture.ComputeTiles(20, 3, 1, 8);

            Assert.AreEqual(3, tiles.Length);
            Assert.AreEqual(new RectInt(0, 0, 8, 3), tiles[0]);
            Assert.AreEqual(new RectInt(8, 0, 8, 3), tiles[1]);
            Assert.AreEqual(new RectInt(16, 0, 4, 3), tiles[2]);
            AssertCoversWithoutOverlap(tiles, 20, 3, 8);
        }

        [Test]
        public void Create_SplitTiles_KeepPixelPositions_AndAreReleased()
        {
            // 幅 24（面幅 4 × 6 面）× 高さ 4。上限 8 なので面ごとの 6 枚になる。画素に位置を書いておく（R = x、G = y）。
            const int Width = 24;
            const int Height = 4;
            byte[] pixels = new byte[Width * Height * 4];
            for (int y = 0; y < Height; y++)
            {
                for (int x = 0; x < Width; x++)
                {
                    int offset = ((y * Width) + x) * 4;
                    pixels[offset] = (byte)x;
                    pixels[offset + 1] = (byte)y;
                    pixels[offset + 2] = 7;
                    pixels[offset + 3] = 255;
                }
            }

            PreviewTexture texture = PreviewTexture.Create(Width, Height, pixels, true, PreviewFilter.Point, 6, 8);
            try
            {
                Assert.AreEqual(Width, texture.Width);
                Assert.AreEqual(Height, texture.Height);
                Assert.AreEqual(6, texture.Tiles.Count);
                foreach (PreviewTexture.Tile tile in texture.Tiles)
                {
                    Assert.AreEqual(4, tile.Texture.width);
                    Assert.AreEqual(4, tile.Texture.height);
                    Assert.AreEqual(1, tile.Texture.mipmapCount);
                    Assert.AreEqual(TextureWrapMode.Clamp, tile.Texture.wrapMode);
                    Color32[] tilePixels = tile.Texture.GetPixels32();
                    for (int y = 0; y < tile.Rect.height; y++)
                    {
                        for (int x = 0; x < tile.Rect.width; x++)
                        {
                            Color32 pixel = tilePixels[(y * tile.Rect.width) + x];
                            Assert.AreEqual(tile.Rect.x + x, pixel.r, $"タイル {tile.Rect} の ({x}, {y}) の x");
                            Assert.AreEqual(tile.Rect.y + y, pixel.g, $"タイル {tile.Rect} の ({x}, {y}) の y");
                        }
                    }
                }

                texture.SetFilter(FilterMode.Bilinear);
                Assert.IsTrue(texture.Tiles.All(tile => tile.Texture.filterMode == FilterMode.Bilinear), "補間の切り替えは全タイルに効く");
            }
            finally
            {
                texture.Destroy();
            }

            int remaining = Resources.FindObjectsOfTypeAll<Texture2D>().Count(t => t.name == PreviewTexture.TextureName);
            Assert.AreEqual(0, remaining, "表示用テクスチャが残らない");
        }

        [Test]
        public void GetTileRect_SingleTile_IsWholeImageRect()
        {
            Rect image = new Rect(-100.3f, 20.7f, 189.44f, 94.72f);

            Rect rect = TextureComparisonView.GetTileRect(image, new RectInt(0, 0, 512, 256), 512, 256);

            Assert.AreEqual(image, rect, "タイルが 1 枚のときは、今までと同じ矩形に描く");
        }

        [Test]
        public void GetTileRect_Faces_ShareEdges_AndCoverImage()
        {
            // 端数のある位置と倍率（全体表示に近い縮小と、拡大）。最初の面と最後の面の端も確かめる。
            foreach (float zoom in new[] { 0.0371f, 1f, 3.3f })
            {
                Rect image = new Rect(-100.3f, 20.7f, 24576 * zoom, 4096 * zoom);
                RectInt[] tiles = PreviewTexture.ComputeTiles(24576, 4096, 6, 16384);
                Rect[] rects = tiles.Select(tile => TextureComparisonView.GetTileRect(image, tile, 24576, 4096)).ToArray();

                Assert.AreEqual(image.xMin, rects[0].xMin, EdgeTolerance, "最初の面の左の辺は画像の左の辺");
                Assert.AreEqual(image.xMax, rects[5].xMax, EdgeTolerance, "最後の面の右の辺は画像の右の辺");
                for (int face = 0; face < 6; face++)
                {
                    Assert.AreEqual(image.yMin, rects[face].yMin, EdgeTolerance);
                    Assert.AreEqual(image.yMax, rects[face].yMax, EdgeTolerance);
                    Assert.Greater(rects[face].width, 0f);
                }

                for (int face = 1; face < 6; face++)
                {
                    Assert.AreEqual(rects[face - 1].xMax, rects[face].xMin, EdgeTolerance, $"面 {face - 1} と面 {face} の境目に隙間も重なりもない（倍率 {zoom}）");
                    Assert.AreEqual(Mathf.Round(rects[face].xMin), rects[face].xMin, EdgeTolerance, "境目は物理ピクセルの境界にそろえる");
                    Assert.AreEqual(image.xMin + (face * 4096 * zoom), rects[face].xMin, 0.51f, "境目のずれは半ピクセル以内");
                }
            }
        }

        [Test]
        public void GetTileRect_Rows_AreFlippedVertically()
        {
            // 画像座標は下が 0。下のタイル（y = 0）は、描画では下（y が大きい側）に来る。
            Rect image = new Rect(10f, 20f, 40f, 160f);
            RectInt[] tiles = PreviewTexture.ComputeTiles(4, 16, 1, 8);
            Assert.AreEqual(2, tiles.Length);

            Rect bottom = TextureComparisonView.GetTileRect(image, tiles[0], 4, 16);
            Rect top = TextureComparisonView.GetTileRect(image, tiles[1], 4, 16);

            Assert.AreEqual(0, tiles[0].y);
            Assert.AreEqual(image.yMax, bottom.yMax, EdgeTolerance);
            Assert.AreEqual(image.yMin, top.yMin, EdgeTolerance);
            Assert.AreEqual(top.yMax, bottom.yMin, EdgeTolerance);
        }

        [Test]
        public void BuildHeatmap_Color_MatchesPreparedImageResult()
        {
            // 差分は画像全体の前処理（PreparedColorImage）を作らずに計算する。前処理を使った今までの計算と、全画素で同じ色になること。
            // アルファ付きの画素（中間灰に合成）と、同じ画素（差 0）も含める。
            DecodedMip a = TestImages.Create(64, 48, (x, y) => ((byte)(x * 4), (byte)(y * 5), (byte)(x + y), (byte)(255 - (x * 3))));
            DecodedMip b = TestImages.Create(64, 48, (x, y) => ((byte)((x * 4) + (y % 7)), (byte)((y * 5) + (x % 5)), (byte)(x + y + (x % 3)), (byte)(255 - (x * 3) + (y % 2))));
            PreparedColorImage preparedA = PreparedColorImage.FromComposite(a, 128);
            PreparedColorImage preparedB = PreparedColorImage.FromComposite(b, 128);

            PreviewTexture heatmap = PreviewTextureBuilder.BuildHeatmap(a, b, PreviewFilter.Point, TextureUsage.ColorWithAlpha);
            try
            {
                Color32[] actual = heatmap.Tiles[0].Texture.GetPixels32();
                int colored = 0;
                for (int index = 0; index < actual.Length; index++)
                {
                    double deltaE = DeltaE2000.Compute(
                        preparedA.Lightness[index], preparedA.A[index], preparedA.B[index],
                        preparedB.Lightness[index], preparedB.A[index], preparedB.B[index]);
                    Color32 expected = PreviewTextureBuilder.HeatColor(deltaE);
                    Assert.AreEqual(new Color32(expected.r, expected.g, expected.b, 255), actual[index], $"画素 {index}");
                    colored += deltaE > 0.0 ? 1 : 0;
                }

                Assert.Greater(colored, actual.Length / 2, "差のある画素が十分にある（比較になっている）");
            }
            finally
            {
                heatmap.Destroy();
            }
        }

        [Test]
        public void HeatColor_Stops()
        {
            Assert.AreEqual((Color32)Color.black, PreviewTextureBuilder.HeatColor(0.0));
            Assert.AreEqual((Color32)Color.blue, PreviewTextureBuilder.HeatColor(1.0));
            Assert.AreEqual((Color32)Color.green, PreviewTextureBuilder.HeatColor(2.0));
            Assert.AreEqual((Color32)Color.yellow, PreviewTextureBuilder.HeatColor(3.0));
            Assert.AreEqual((Color32)Color.red, PreviewTextureBuilder.HeatColor(5.0));
            Assert.AreEqual((Color32)Color.red, PreviewTextureBuilder.HeatColor(100.0));
            Assert.AreEqual((Color32)Color.Lerp(Color.yellow, Color.red, 0.5f), PreviewTextureBuilder.HeatColor(4.0));
        }

        private static void AssertCoversWithoutOverlap(RectInt[] tiles, int width, int height, int maxSize)
        {
            int[] counts = new int[width * height];
            foreach (RectInt tile in tiles)
            {
                Assert.LessOrEqual(tile.width, maxSize);
                Assert.LessOrEqual(tile.height, maxSize);
                for (int y = tile.yMin; y < tile.yMax; y++)
                {
                    for (int x = tile.xMin; x < tile.xMax; x++)
                    {
                        counts[(y * width) + x]++;
                    }
                }
            }

            Assert.IsTrue(counts.All(count => count == 1), "タイルを合わせると、画像全体を重なりなく覆う");
        }
    }
}
