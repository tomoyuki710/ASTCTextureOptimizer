using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 1 mip の色指標（仕様第6.2節）: ΔE2000（平均/p95/p99/最大）、PSNR、輝度 SSIM、局所タイル、高エッジタイル。
    /// </summary>
    public static class ColorMetrics
    {
        public const double DeltaEResolution = 0.001;
        public const double DeltaEHistogramMaximum = 100.0;

        public static MipColorMetrics Evaluate(PreparedColorImage reference, PreparedColorImage candidate, int mipLevel, MetricsParameters parameters)
        {
            if (reference.Width != candidate.Width || reference.Height != candidate.Height)
            {
                throw new ArgumentException("Reference and candidate dimensions differ.");
            }

            int width = reference.Width;
            int height = reference.Height;
            float[] deltaE = new float[width * height];
            int[] deltaEBins = new int[width * height];
            PercentileHistogram histogram = new PercentileHistogram(DeltaEResolution, DeltaEHistogramMaximum);
            double[] rowDeltaESums = new double[height];
            double[] rowMaxima = new double[height];
            double[] rowSquaredErrors = new double[height];

            MetricsProfiling.DeltaE.Begin();
            Parallel.For(0, height, row =>
            {
                double sum = 0;
                double maximum = 0;
                double squaredError = 0;
                for (int column = 0; column < width; column++)
                {
                    int index = (row * width) + column;
                    double value = DeltaE2000.Compute(
                        reference.Lightness[index], reference.A[index], reference.B[index],
                        candidate.Lightness[index], candidate.A[index], candidate.B[index]);
                    float stored = (float)value;
                    deltaE[index] = stored;

                    // 分位は、float に丸めた値から求める（合計テーブルと同じ値）。
                    deltaEBins[index] = histogram.GetIndex(stored);
                    sum += value;
                    maximum = Math.Max(maximum, value);

                    double dr = reference.Red[index] - candidate.Red[index];
                    double dg = reference.Green[index] - candidate.Green[index];
                    double db = reference.Blue[index] - candidate.Blue[index];
                    squaredError += (dr * dr) + (dg * dg) + (db * db);
                }

                rowDeltaESums[row] = sum;
                rowMaxima[row] = maximum;
                rowSquaredErrors[row] = squaredError;
            });
            MetricsProfiling.DeltaE.End();

            double totalDeltaE = 0;
            double maxDeltaE = 0;
            double totalSquaredError = 0;
            for (int row = 0; row < height; row++)
            {
                totalDeltaE += rowDeltaESums[row];
                maxDeltaE = Math.Max(maxDeltaE, rowMaxima[row]);
                totalSquaredError += rowSquaredErrors[row];
            }

            MetricsProfiling.Histogram.Begin();
            histogram.AddIndices(deltaEBins);

            MetricsProfiling.Histogram.End();

            double mse = totalSquaredError / (width * (double)height * 3.0);
            MetricsProfiling.Ssim.Begin();
            SsimResult ssim = SsimEvaluator.Evaluate(reference.Luma, candidate.Luma, width, height);
            MetricsProfiling.Ssim.End();

            MipColorMetrics metrics = new MipColorMetrics
            {
                MipLevel = mipLevel,
                Width = width,
                Height = height,
                MeanDeltaE = totalDeltaE / (width * (double)height),
                P95DeltaE = histogram.GetPercentile(0.95),
                P99DeltaE = histogram.GetPercentile(0.99),
                MaxDeltaE = maxDeltaE,
                IsExactMatch = mse == 0,
                Psnr = mse == 0 ? 0 : 10.0 * Math.Log10(1.0 / mse),
                Ssim = ssim.Mean,
                SsimWindow = ssim.Window,
            };

            MetricsProfiling.Tiles.Begin();
            EvaluateTiles(metrics, reference, deltaE, ssim, parameters);
            MetricsProfiling.Tiles.End();
            return metrics;
        }

        private static void EvaluateTiles(MipColorMetrics metrics, PreparedColorImage reference, float[] deltaE, SsimResult ssim, MetricsParameters parameters)
        {
            int width = reference.Width;
            int height = reference.Height;
            int tileSize = TileLayout.ChooseTileSize(width, height, parameters);
            metrics.TileSize = tileSize;
            if (tileSize == 0)
            {
                return;
            }

            MetricsProfiling.SummedArea.Begin();
            SummedAreaTable deltaETable = new SummedAreaTable(deltaE, width, height);
            SummedAreaTable gradientTable = reference.GetGradientTable();
            SummedAreaTable ssimTable = ssim.Mean.HasValue ? new SummedAreaTable(ssim.Map, ssim.MapWidth, ssim.MapHeight) : null;
            MetricsProfiling.SummedArea.End();
            int radius = ssim.Radius;

            List<int> xs = TileLayout.GetStarts(width, tileSize);
            List<int> ys = TileLayout.GetStarts(height, tileSize);
            foreach (int ty in ys)
            {
                foreach (int tx in xs)
                {
                    double tileDeltaE = deltaETable.Mean(tx, ty, tx + tileSize, ty + tileSize) ?? 0;
                    double? tileSsim = ssimTable?.Mean(tx - radius, ty - radius, tx + tileSize - radius, ty + tileSize - radius);

                    if (!metrics.MaxTileMeanDeltaE.HasValue || tileDeltaE > metrics.MaxTileMeanDeltaE.Value)
                    {
                        metrics.MaxTileMeanDeltaE = tileDeltaE;
                        metrics.WorstTileX = tx;
                        metrics.WorstTileY = ty;
                    }

                    if (tileSsim.HasValue && (!metrics.MinTileSsim.HasValue || tileSsim.Value < metrics.MinTileSsim.Value))
                    {
                        metrics.MinTileSsim = tileSsim;
                    }

                    double gradient = gradientTable.Mean(tx, ty, tx + tileSize, ty + tileSize) ?? 0;
                    if (gradient < parameters.HighEdgeGradientThreshold)
                    {
                        continue;
                    }

                    metrics.HighEdgeTileCount++;
                    if (!metrics.HighEdgeMaxTileMeanDeltaE.HasValue || tileDeltaE > metrics.HighEdgeMaxTileMeanDeltaE.Value)
                    {
                        metrics.HighEdgeMaxTileMeanDeltaE = tileDeltaE;
                    }

                    if (tileSsim.HasValue && (!metrics.HighEdgeMinTileSsim.HasValue || tileSsim.Value < metrics.HighEdgeMinTileSsim.Value))
                    {
                        metrics.HighEdgeMinTileSsim = tileSsim;
                    }
                }
            }
        }
    }
}
