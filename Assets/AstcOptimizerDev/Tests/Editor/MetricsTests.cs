using System.Collections.Generic;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;

namespace AstcOptimizerDev.Tests
{
    public class MetricsTests
    {
        // Sharma, Wu, Dalal (2005) "The CIEDE2000 Color-Difference Formula" の検証データ（34 組）。
        private static readonly double[][] SharmaData =
        {
            new[] { 50.0000, 2.6772, -79.7751, 50.0000, 0.0000, -82.7485, 2.0425 },
            new[] { 50.0000, 3.1571, -77.2803, 50.0000, 0.0000, -82.7485, 2.8615 },
            new[] { 50.0000, 2.8361, -74.0200, 50.0000, 0.0000, -82.7485, 3.4412 },
            new[] { 50.0000, -1.3802, -84.2814, 50.0000, 0.0000, -82.7485, 1.0000 },
            new[] { 50.0000, -1.1848, -84.8006, 50.0000, 0.0000, -82.7485, 1.0000 },
            new[] { 50.0000, -0.9009, -85.5211, 50.0000, 0.0000, -82.7485, 1.0000 },
            new[] { 50.0000, 0.0000, 0.0000, 50.0000, -1.0000, 2.0000, 2.3669 },
            new[] { 50.0000, -1.0000, 2.0000, 50.0000, 0.0000, 0.0000, 2.3669 },
            new[] { 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0009, 7.1792 },
            new[] { 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0010, 7.1792 },
            new[] { 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0011, 7.2195 },
            new[] { 50.0000, 2.4900, -0.0010, 50.0000, -2.4900, 0.0012, 7.2195 },
            new[] { 50.0000, -0.0010, 2.4900, 50.0000, 0.0009, -2.4900, 4.8045 },
            new[] { 50.0000, -0.0010, 2.4900, 50.0000, 0.0010, -2.4900, 4.8045 },
            new[] { 50.0000, -0.0010, 2.4900, 50.0000, 0.0011, -2.4900, 4.7461 },
            new[] { 50.0000, 2.5000, 0.0000, 50.0000, 0.0000, -2.5000, 4.3065 },
            new[] { 50.0000, 2.5000, 0.0000, 73.0000, 25.0000, -18.0000, 27.1492 },
            new[] { 50.0000, 2.5000, 0.0000, 61.0000, -5.0000, 29.0000, 22.8977 },
            new[] { 50.0000, 2.5000, 0.0000, 56.0000, -27.0000, -3.0000, 31.9030 },
            new[] { 50.0000, 2.5000, 0.0000, 58.0000, 24.0000, 15.0000, 19.4535 },
            new[] { 50.0000, 2.5000, 0.0000, 50.0000, 3.1736, 0.5854, 1.0000 },
            new[] { 50.0000, 2.5000, 0.0000, 50.0000, 3.2972, 0.0000, 1.0000 },
            new[] { 50.0000, 2.5000, 0.0000, 50.0000, 1.8634, 0.5757, 1.0000 },
            new[] { 50.0000, 2.5000, 0.0000, 50.0000, 3.2592, 0.3350, 1.0000 },
            new[] { 60.2574, -34.0099, 36.2677, 60.4626, -34.1751, 39.4387, 1.2644 },
            new[] { 63.0109, -31.0961, -5.8663, 62.8187, -29.7946, -4.0864, 1.2630 },
            new[] { 61.2901, 3.7196, -5.3901, 61.4292, 2.2480, -4.9620, 1.8731 },
            new[] { 35.0831, -44.1164, 3.7933, 35.0232, -40.0716, 1.5901, 1.8645 },
            new[] { 22.7233, 20.0904, -46.6940, 23.0331, 14.9730, -42.5619, 2.0373 },
            new[] { 36.4612, 47.8580, 18.3852, 36.2715, 50.5065, 21.2231, 1.4146 },
            new[] { 90.8027, -2.0831, 1.4410, 91.1528, -1.6435, 0.0447, 1.4441 },
            new[] { 90.9257, -0.5406, -0.9208, 88.6381, -0.8985, -0.7239, 1.5381 },
            new[] { 6.7747, -0.2908, -2.4247, 5.8714, -0.0985, -2.2286, 0.6377 },
            new[] { 2.0776, 0.0795, -1.1350, 0.9033, -0.0636, -0.5514, 0.9082 },
        };

        private static readonly MetricsParameters Parameters = MetricsParameters.CreateDefault();

        [Test]
        public void DeltaE2000_MatchesSharmaTestData()
        {
            for (int i = 0; i < SharmaData.Length; i++)
            {
                double[] d = SharmaData[i];
                double forward = DeltaE2000.Compute(d[0], d[1], d[2], d[3], d[4], d[5]);
                double backward = DeltaE2000.Compute(d[3], d[4], d[5], d[0], d[1], d[2]);
                Assert.AreEqual(d[6], forward, 1e-4, $"pair {i + 1}");
                Assert.AreEqual(d[6], backward, 1e-4, $"pair {i + 1} (reversed)");
            }
        }

        [Test]
        public void SrgbToLab_KnownValues()
        {
            ColorSpaceConversion.LinearRgbToLab(1, 1, 1, out double l, out double a, out double b);
            Assert.AreEqual(100.0, l, 0.01);
            Assert.AreEqual(0.0, a, 0.01);
            Assert.AreEqual(0.0, b, 0.01);

            ColorSpaceConversion.LinearRgbToLab(1, 0, 0, out l, out a, out b);
            Assert.AreEqual(53.24, l, 0.01);
            Assert.AreEqual(80.09, a, 0.01);
            Assert.AreEqual(67.20, b, 0.01);

            ColorSpaceConversion.LinearRgbToLab(0, 0, 0, out l, out a, out b);
            Assert.AreEqual(0.0, l, 1e-9);
        }

        [Test]
        public void IdenticalImages_PerfectScores()
        {
            DecodedMip image = TestImages.Textured(128, 96);
            MipColorMetrics metrics = Evaluate(image, image);
            Assert.AreEqual(0.0, metrics.MeanDeltaE);
            Assert.AreEqual(0.0, metrics.P99DeltaE);
            Assert.AreEqual(0.0, metrics.MaxDeltaE);
            Assert.IsTrue(metrics.IsExactMatch, "PSNR = inf");
            Assert.AreEqual(1.0, metrics.Ssim.Value, 1e-12);
            Assert.AreEqual(1.0, metrics.MinTileSsim.Value, 1e-12);
            Assert.AreEqual(0.0, metrics.MaxTileMeanDeltaE.Value);
        }

        [Test]
        public void ConstantImages_SsimHandled()
        {
            DecodedMip gray = TestImages.Solid(32, 32, 128, 128, 128);
            Assert.AreEqual(1.0, Evaluate(gray, gray).Ssim.Value, 1e-12);

            DecodedMip lighter = TestImages.Solid(32, 32, 140, 140, 140);
            MipColorMetrics metrics = Evaluate(gray, lighter);
            Assert.Less(metrics.Ssim.Value, 1.0);
            Assert.IsFalse(metrics.IsExactMatch);
        }

        [TestCase(1, 1, 1)]
        [TestCase(2, 2, 1)]
        [TestCase(4, 4, 3)]
        [TestCase(8, 8, 7)]
        [TestCase(256, 4, 3)]
        [TestCase(64, 64, 11)]
        public void SmallImages_SsimWindowShrinks(int width, int height, int expectedWindow)
        {
            Assert.AreEqual(expectedWindow, SsimEvaluator.ChooseWindow(width, height));
            DecodedMip image = TestImages.Textured(width, height);
            MipColorMetrics metrics = Evaluate(image, image);
            if (expectedWindow < SsimEvaluator.MinimumWindow)
            {
                Assert.IsFalse(metrics.Ssim.HasValue, "ウィンドウを確保できない場合は適用不可（null）");
            }
            else
            {
                Assert.AreEqual(1.0, metrics.Ssim.Value, 1e-12);
            }

            Assert.AreEqual(0.0, metrics.MeanDeltaE);
        }

        [Test]
        public void UniformColorShift_AllStatisticsEqual()
        {
            DecodedMip reference = TestImages.Solid(64, 64, 128, 128, 128);
            DecodedMip candidate = TestImages.Solid(64, 64, 134, 128, 128);
            MipColorMetrics metrics = Evaluate(reference, candidate);

            ColorSpaceConversion.LinearRgbToLab(ColorSpaceConversion.SrgbByteToLinear(128), ColorSpaceConversion.SrgbByteToLinear(128), ColorSpaceConversion.SrgbByteToLinear(128), out double l1, out double a1, out double b1);
            ColorSpaceConversion.LinearRgbToLab(ColorSpaceConversion.SrgbByteToLinear(134), ColorSpaceConversion.SrgbByteToLinear(128), ColorSpaceConversion.SrgbByteToLinear(128), out double l2, out double a2, out double b2);
            double expected = DeltaE2000.Compute(l1, a1, b1, l2, a2, b2);

            Assert.AreEqual(expected, metrics.MeanDeltaE, 1e-4);
            Assert.AreEqual(expected, metrics.MaxDeltaE, 1e-4);
            Assert.That(metrics.P99DeltaE, Is.InRange(expected - 1e-4, expected + ColorMetrics.DeltaEResolution + 1e-4), "パーセンタイルは分解能 1 つ分まで安全側");
        }

        [Test]
        public void LocalDegradation_DetectedByTilesButNotByGlobalMean()
        {
            DecodedMip reference = TestImages.Textured(256, 256);
            // 16x16 の領域だけ大きく劣化させる（全体の 0.4%）。
            DecodedMip candidate = TestImages.Modify(reference, (x, y, rgba, offset) =>
            {
                bool isInside = x >= 200 && x < 216 && y >= 40 && y < 56;
                if (isInside)
                {
                    rgba[offset] = (byte)(255 - rgba[offset]);
                    rgba[offset + 1] = 0;
                }

                return isInside;
            });

            MipColorMetrics metrics = Evaluate(reference, candidate);
            Assert.Less(metrics.MeanDeltaE, 1.0, "全体平均では見逃す程度の劣化");
            Assert.AreEqual(64, metrics.TileSize);
            // 16x16 の劣化は 64x64 タイルの 1/16 なのでタイル平均は薄まるが、全体平均よりは大幅に大きい。
            Assert.Greater(metrics.MaxTileMeanDeltaE.Value, metrics.MeanDeltaE * 10.0, "局所タイルで検出");
            Assert.Less(metrics.MinTileSsim.Value, 0.95, "局所タイル SSIM で検出");
            Assert.That(metrics.WorstTileX, Is.InRange(200 - 63, 215));
            Assert.That(metrics.WorstTileY, Is.InRange(40 - 63, 55));
        }

        [Test]
        public void PercentileHistogram_NearestRank()
        {
            PercentileHistogram histogram = new PercentileHistogram(0.001, 100);
            for (int i = 1; i <= 100; i++)
            {
                histogram.Add(i / 100.0);
            }

            Assert.AreEqual(0.95, histogram.GetPercentile(0.95), 1e-9);
            Assert.AreEqual(0.99, histogram.GetPercentile(0.99), 1e-9);
            Assert.AreEqual(1.00, histogram.GetPercentile(1.0), 1e-9);
        }

        [Test]
        public void TileLayout_CoversWholeImage()
        {
            CollectionAssert.AreEqual(new List<int> { 0, 16, 32, 48, 64, 68 }, TileLayout.GetStarts(100, 32));
            CollectionAssert.AreEqual(new List<int> { 0 }, TileLayout.GetStarts(32, 32));
            Assert.AreEqual(0, TileLayout.GetStarts(31, 32).Count);
            Assert.AreEqual(64, TileLayout.ChooseTileSize(128, 512, Parameters));
            Assert.AreEqual(32, TileLayout.ChooseTileSize(127, 512, Parameters));
            Assert.AreEqual(0, TileLayout.ChooseTileSize(31, 512, Parameters));
        }

        [Test]
        public void SummedAreaTable_Mean()
        {
            float[] values = { 1, 2, 3, 4, 5, 6 };
            SummedAreaTable table = new SummedAreaTable(values, 3, 2);
            Assert.AreEqual(3.5, table.Mean(0, 0, 3, 2).Value, 1e-12);
            Assert.AreEqual(5.5, table.Mean(1, 1, 3, 2).Value, 1e-12);
            Assert.IsFalse(table.Mean(3, 0, 3, 2).HasValue);
        }

        [Test]
        public void SummedAreaTable_MatchesSequentialConstruction_Exactly()
        {
            // 並列で作る合計テーブルが、1 つのループで順に作った場合と、最後の桁まで同じ値になること。
            // 負の値（SSIM のマップに出る）と、幅や高さが 1 の画像も含める。
            int[][] sizes = { new[] { 1, 1 }, new[] { 1, 37 }, new[] { 37, 1 }, new[] { 5, 3 }, new[] { 67, 41 }, new[] { 300, 129 } };
            System.Random random = new System.Random(12345);
            foreach (int[] size in sizes)
            {
                int width = size[0];
                int height = size[1];
                float[] values = new float[width * height];
                for (int i = 0; i < values.Length; i++)
                {
                    values[i] = (float)((random.NextDouble() * 2.0) - 0.5);
                }

                int stride = width + 1;
                double[] expected = new double[stride * (height + 1)];
                for (int y = 0; y < height; y++)
                {
                    double rowSum = 0;
                    for (int x = 0; x < width; x++)
                    {
                        rowSum += values[(y * width) + x];
                        expected[((y + 1) * stride) + x + 1] = expected[(y * stride) + x + 1] + rowSum;
                    }
                }

                SummedAreaTable table = new SummedAreaTable(values, width, height);
                for (int y1 = 1; y1 <= height; y1++)
                {
                    for (int x1 = 1; x1 <= width; x1++)
                    {
                        // 原点からの矩形の平均は、テーブルの値そのものを面積で割ったもの。
                        double expectedMean = expected[(y1 * stride) + x1] / (x1 * (double)y1);
                        Assert.AreEqual(expectedMean, table.Mean(0, 0, x1, y1).Value, $"{width}x{height} ({x1},{y1})");
                    }
                }
            }
        }

        [Test]
        public void PercentileHistogram_AddIndices_EqualsAdd()
        {
            PercentileHistogram one = new PercentileHistogram(0.001, 100);
            PercentileHistogram batch = new PercentileHistogram(0.001, 100);
            System.Random random = new System.Random(6789);
            int[] indices = new int[5000];
            for (int i = 0; i < indices.Length; i++)
            {
                // 範囲の外（負の値と、上限を超える値）も入れる。
                float value = (float)((random.NextDouble() * 130.0) - 10.0);
                one.Add(value);
                indices[i] = batch.GetIndex(value);
            }

            batch.AddIndices(indices);
            foreach (double percentile in new[] { 0.01, 0.5, 0.95, 0.99, 1.0 })
            {
                Assert.AreEqual(one.GetPercentile(percentile), batch.GetPercentile(percentile), $"percentile {percentile}");
            }
        }

        private static MipColorMetrics Evaluate(DecodedMip reference, DecodedMip candidate)
        {
            return ColorMetrics.Evaluate(PreparedColorImage.FromOpaque(reference), PreparedColorImage.FromOpaque(candidate), 0, Parameters);
        }
    }
}
