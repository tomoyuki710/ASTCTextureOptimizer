using System;
using System.Collections.Generic;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 1 mip のアルファ指標（仕様第6.5節）。アルファを独立した線形データとして評価し、
    /// cutoff ごとの分類不一致と、単色背景への合成結果の色指標を計算する。
    /// </summary>
    public static class AlphaMetrics
    {
        /// <param name="referenceComposites">参照を各背景に合成した前処理済み画像（parameters.CompositeBackgrounds と同順）。</param>
        /// <param name="cutoffs">評価する cutoff（0..1）。判定に使う既知の cutoff と参考用の cutoff の両方を渡してよい。</param>
        public static MipAlphaMetrics Evaluate(
            DecodedMip reference,
            DecodedMip candidate,
            IReadOnlyList<PreparedColorImage> referenceComposites,
            int mipLevel,
            IReadOnlyList<double> cutoffs,
            MetricsParameters parameters)
        {
            if (reference.Width != candidate.Width || reference.Height != candidate.Height)
            {
                throw new ArgumentException("Reference and candidate dimensions differ.");
            }

            int width = reference.Width;
            int height = reference.Height;
            int count = width * height;
            byte[] referenceRgba = reference.Rgba32;
            byte[] candidateRgba = candidate.Rgba32;

            MetricsProfiling.Alpha.Begin();
            long[] errorCounts = new long[256];
            float[] errors = new float[count];
            long errorSum = 0;
            int maxError = 0;
            for (int i = 0; i < count; i++)
            {
                int error = Math.Abs(referenceRgba[(i * 4) + 3] - candidateRgba[(i * 4) + 3]);
                errorCounts[error]++;
                errors[i] = error / 255f;
                errorSum += error;
                maxError = Math.Max(maxError, error);
            }

            MipAlphaMetrics metrics = new MipAlphaMetrics
            {
                MipLevel = mipLevel,
                Width = width,
                Height = height,
                AlphaMae = errorSum / (255.0 * count),
                AlphaP95 = Percentile(errorCounts, count, 0.95) / 255.0,
                AlphaP99 = Percentile(errorCounts, count, 0.99) / 255.0,
                AlphaMax = maxError / 255.0,
            };

            int tileSize = TileLayout.ChooseTileSize(width, height, parameters);
            if (tileSize > 0)
            {
                SummedAreaTable table = new SummedAreaTable(errors, width, height);
                foreach (int ty in TileLayout.GetStarts(height, tileSize))
                {
                    foreach (int tx in TileLayout.GetStarts(width, tileSize))
                    {
                        double tileMae = table.Mean(tx, ty, tx + tileSize, ty + tileSize) ?? 0;
                        if (!metrics.MaxTileAlphaMae.HasValue || tileMae > metrics.MaxTileAlphaMae.Value)
                        {
                            metrics.MaxTileAlphaMae = tileMae;
                        }
                    }
                }
            }

            foreach (double cutoff in cutoffs)
            {
                metrics.Cutoffs.Add(EvaluateCutoff(referenceRgba, candidateRgba, count, cutoff));
            }

            MetricsProfiling.Alpha.End();
            for (int i = 0; i < parameters.CompositeBackgrounds.Length; i++)
            {
                byte background = parameters.CompositeBackgrounds[i];
                PreparedColorImage candidateComposite = PreparedColorImage.FromComposite(candidate, background);
                metrics.Composites.Add(new CompositeMetrics
                {
                    Background = DescribeBackground(background),
                    Color = ColorMetrics.Evaluate(referenceComposites[i], candidateComposite, mipLevel, parameters),
                });
            }

            return metrics;
        }

        public static string DescribeBackground(byte background)
        {
            return $"sRGB{background}";
        }

        /// <summary>
        /// Unity の clip(alpha - cutoff) と同じく、alpha &gt;= cutoff を不透明（描画される）とみなす。
        /// </summary>
        public static CutoffMetrics EvaluateCutoff(byte[] referenceRgba, byte[] candidateRgba, int count, double cutoff)
        {
            long mismatches = 0;
            long referenceOpaque = 0;
            long candidateOpaque = 0;
            for (int i = 0; i < count; i++)
            {
                bool isReferenceOpaque = referenceRgba[(i * 4) + 3] / 255.0 >= cutoff;
                bool isCandidateOpaque = candidateRgba[(i * 4) + 3] / 255.0 >= cutoff;
                if (isReferenceOpaque)
                {
                    referenceOpaque++;
                }

                if (isCandidateOpaque)
                {
                    candidateOpaque++;
                }

                if (isReferenceOpaque != isCandidateOpaque)
                {
                    mismatches++;
                }
            }

            return new CutoffMetrics
            {
                Cutoff = cutoff,
                MismatchRate = mismatches / (double)count,
                AreaDifferencePp = Math.Abs(referenceOpaque - candidateOpaque) * 100.0 / count,
                ReferenceOpaqueRate = referenceOpaque / (double)count,
            };
        }

        private static int Percentile(long[] counts, long total, double percentile)
        {
            long rank = Math.Max(1, (long)Math.Ceiling(percentile * total));
            long cumulative = 0;
            for (int i = 0; i < counts.Length; i++)
            {
                cumulative += counts[i];
                if (cumulative >= rank)
                {
                    return i;
                }
            }

            return counts.Length - 1;
        }
    }
}
