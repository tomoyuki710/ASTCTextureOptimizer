using System;
using System.Threading.Tasks;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// データ用テクスチャ（sRGB オフ）の指標（仕様第6.4節）。格納値をガンマ変換せずに、R・G・B・A をチャンネルごとに評価する。
    /// チャンネルの意味（Metallic・AO など）は分からないので、4 つとも同じ基準で評価する（仕様 L327）。
    /// </summary>
    public static class ChannelMetrics
    {
        public const int ChannelCount = 4;

        /// <summary>二値とみなす値の範囲（0..1）。参照の画素のうち、これ以下かこれ以上（1 − 値）の割合で判定する。</summary>
        public const double BinaryMargin = 0.1;

        /// <summary>参照の画素のうちこの割合以上が 0 付近か 1 付近なら、二値に近いチャンネルとみなす。</summary>
        public const double BinaryRateMin = 0.98;

        /// <summary>二値チャンネルの分類の境（Metallic などで使われる 0.5）。</summary>
        public const double BinaryThreshold = 0.5;

        private const int BinaryLow = (int)(BinaryMargin * 255);
        private const int BinaryHigh = 255 - BinaryLow;

        public static MipChannelMetrics Evaluate(DecodedMip reference, DecodedMip candidate, int mipLevel, MetricsParameters parameters)
        {
            if (reference.Width != candidate.Width || reference.Height != candidate.Height)
            {
                throw new ArgumentException("Reference and candidate dimensions differ.");
            }

            int width = reference.Width;
            int height = reference.Height;
            int tileSize = TileLayout.ChooseTileSize(width, height, parameters);
            MipChannelMetrics metrics = new MipChannelMetrics
            {
                MipLevel = mipLevel,
                Width = width,
                Height = height,
                TileSize = tileSize,
            };

            // チャンネルは互いに独立なので並列で評価し、結果はチャンネルの順にまとめる（最悪のタイルの選び方は変えない）。
            ChannelErrorMetrics[] channelResults = new ChannelErrorMetrics[ChannelCount];
            int[] tileXs = new int[ChannelCount];
            int[] tileYs = new int[ChannelCount];
            Parallel.For(0, ChannelCount, channel =>
            {
                channelResults[channel] = EvaluateChannel(reference, candidate, channel, tileSize, out int x, out int y);
                tileXs[channel] = x;
                tileYs[channel] = y;
            });

            double worstTileMae = -1;
            for (int channel = 0; channel < ChannelCount; channel++)
            {
                ChannelErrorMetrics channelMetrics = channelResults[channel];
                int tileX = tileXs[channel];
                int tileY = tileYs[channel];
                metrics.Channels.Add(channelMetrics);
                bool isWorse = channelMetrics.MaxTileMae.HasValue && channelMetrics.MaxTileMae.Value > worstTileMae;
                if (isWorse)
                {
                    worstTileMae = channelMetrics.MaxTileMae.Value;
                    metrics.WorstTileX = tileX;
                    metrics.WorstTileY = tileY;
                }
            }

            return metrics;
        }

        public static string GetChannelName(int channel)
        {
            switch (channel)
            {
                case 0:
                    return "R";
                case 1:
                    return "G";
                case 2:
                    return "B";
                default:
                    return "A";
            }
        }

        private static ChannelErrorMetrics EvaluateChannel(
            DecodedMip reference,
            DecodedMip candidate,
            int channel,
            int tileSize,
            out int worstTileX,
            out int worstTileY)
        {
            worstTileX = 0;
            worstTileY = 0;
            int width = reference.Width;
            int height = reference.Height;
            int count = width * height;
            byte[] referenceRgba = reference.Rgba32;
            byte[] candidateRgba = candidate.Rgba32;

            long[] histogram = new long[256];
            float[] errors = new float[count];
            long errorSum = 0;
            int maxError = 0;
            long binaryCount = 0;
            long mismatches = 0;
            for (int i = 0; i < count; i++)
            {
                int referenceValue = referenceRgba[(i * 4) + channel];
                int candidateValue = candidateRgba[(i * 4) + channel];
                int error = Math.Abs(referenceValue - candidateValue);
                histogram[error]++;
                errors[i] = error / 255f;
                errorSum += error;
                maxError = Math.Max(maxError, error);

                bool isNearBinary = referenceValue <= BinaryLow || referenceValue >= BinaryHigh;
                if (isNearBinary)
                {
                    binaryCount++;
                }

                bool isReferenceHigh = referenceValue / 255.0 >= BinaryThreshold;
                bool isCandidateHigh = candidateValue / 255.0 >= BinaryThreshold;
                if (isReferenceHigh != isCandidateHigh)
                {
                    mismatches++;
                }
            }

            ChannelErrorMetrics metrics = new ChannelErrorMetrics
            {
                Channel = channel,
                Mae = errorSum / (255.0 * count),
                P95 = Percentile(histogram, count, 0.95) / 255.0,
                P99 = Percentile(histogram, count, 0.99) / 255.0,
                Max = maxError / 255.0,
                IsBinary = binaryCount >= BinaryRateMin * count,
                MismatchRate = mismatches / (double)count,
            };

            if (tileSize <= 0)
            {
                return metrics;
            }

            SummedAreaTable table = new SummedAreaTable(errors, width, height);
            foreach (int ty in TileLayout.GetStarts(height, tileSize))
            {
                foreach (int tx in TileLayout.GetStarts(width, tileSize))
                {
                    double tileMae = table.Mean(tx, ty, tx + tileSize, ty + tileSize) ?? 0;
                    if (!metrics.MaxTileMae.HasValue || tileMae > metrics.MaxTileMae.Value)
                    {
                        metrics.MaxTileMae = tileMae;
                        worstTileX = tx;
                        worstTileY = ty;
                    }
                }
            }

            return metrics;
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
