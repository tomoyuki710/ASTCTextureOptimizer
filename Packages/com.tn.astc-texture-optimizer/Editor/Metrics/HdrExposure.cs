using System;
using System.Collections.Generic;
using System.Threading.Tasks;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// HDR の素材の測り方。HDR の値に露出（2 の EV 乗）を掛け、0〜1 に切り詰めて sRGB の 8 ビットの画像にし、
    /// 今の色の指標で測る。露出は素材の明るさの分布から数段階を決め、全部の露出の中の最悪値で判定する。
    /// ここの定数や計算を変えたら <see cref="EvaluatorVersion"/> を上げる（HDR の素材だけ測り直しになる）。
    /// <see cref="MetricsParameters"/> に置かないのは、そこに項目を足すと全素材のキャッシュの鍵が変わるため。
    /// </summary>
    public static class HdrExposure
    {
        /// <summary>HDR の素材の評価器の版。</summary>
        public const int EvaluatorVersion = 1;

        /// <summary>明るい側の端: 輝度のこの分位が 1 になる露出。</summary>
        public const double BrightPercentile = 0.99;

        /// <summary>暗い側の端: 輝度のこの分位が <see cref="MiddleGray"/> になる露出。</summary>
        public const double DarkPercentile = 0.10;

        public const double MiddleGray = 0.18;

        /// <summary>
        /// 最初に測る露出の段の数の上限（解析の時間を抑えるため）。範囲の段がこれより多いときは間引いて測り、
        /// 一番悪かった露出の両隣がまだなら追加で測る（<see cref="SelectCoarse"/>、<see cref="GetNeighbors"/>）。
        /// </summary>
        public const int MaxStepCount = 5;

        public const int MinimumEv = -16;
        public const int MaximumEv = 16;

        /// <summary>RGBM の倍率の上限（色空間が Linear のときの Unity の値。5 の 2.2 乗）。</summary>
        public const float RgbmRange = 34.493242f;

        private const double RgbmGamma = 2.2;

        // 輝度の分位は、log2(輝度) のヒストグラムで求める（並べ替えより速く、結果が決まっている）。
        private const double HistogramMinimumLog = -24.0;
        private const double HistogramMaximumLog = 24.0;
        private const int HistogramBinsPerStop = 100;
        private const int HistogramBinCount = (int)((HistogramMaximumLog - HistogramMinimumLog) * HistogramBinsPerStop);

        private const int EncodeTableSize = 65536;
        private static readonly byte[] EncodeTable = CreateEncodeTable();
        private static readonly float[] SrgbToLinearTable = CreateSrgbToLinearTable();
        private static readonly float[] RgbmMultiplierTable = CreateRgbmMultiplierTable();

        /// <summary>
        /// 露出の範囲（EV、昇順、1 EV ごと）を、HDR の画像（RGBA、リニア）の輝度の分布から決める。
        /// 明るい部分が収まる露出から、暗い部分が見える露出まで。
        /// </summary>
        public static int[] SelectExposures(float[] hdrRgba)
        {
            long[] histogram = new long[HistogramBinCount];
            long count = 0;
            for (int i = 0; i + 3 < hdrRgba.Length; i += 4)
            {
                double luminance = (0.2126 * hdrRgba[i]) + (0.7152 * hdrRgba[i + 1]) + (0.0722 * hdrRgba[i + 2]);
                if (double.IsNaN(luminance) || double.IsInfinity(luminance))
                {
                    continue;
                }

                double log = luminance > 0 ? Math.Log(luminance, 2.0) : HistogramMinimumLog;
                int bin = (int)((log - HistogramMinimumLog) * HistogramBinsPerStop);
                histogram[Math.Max(0, Math.Min(HistogramBinCount - 1, bin))]++;
                count++;
            }

            if (count == 0)
            {
                return new[] { 0 };
            }

            double brightLog = PercentileLog(histogram, count, BrightPercentile);
            double darkLog = PercentileLog(histogram, count, DarkPercentile);
            double lowExact = -brightLog;
            double highExact = Math.Log(MiddleGray, 2.0) - darkLog;
            int low = Clamp((int)Math.Floor(lowExact));
            int high = Clamp((int)Math.Ceiling(highExact));
            if (high <= low)
            {
                // 明暗の差が小さい素材: 中央の 1 段だけ。
                return new[] { Clamp((int)Math.Round((lowExact + highExact) / 2.0)) };
            }

            int[] exposures = new int[high - low + 1];
            for (int i = 0; i < exposures.Length; i++)
            {
                exposures[i] = low + i;
            }

            return exposures;
        }

        /// <summary>最初に測る露出: 範囲が <see cref="MaxStepCount"/> 段以下ならすべて、多ければ両端を含めて等間隔に間引いたもの。</summary>
        public static List<int> SelectCoarse(IReadOnlyList<int> exposures)
        {
            List<int> coarse = new List<int>();
            if (exposures.Count <= MaxStepCount)
            {
                coarse.AddRange(exposures);
                return coarse;
            }

            for (int step = 0; step < MaxStepCount; step++)
            {
                int index = (int)Math.Round(step * (exposures.Count - 1) / (double)(MaxStepCount - 1), MidpointRounding.AwayFromZero);
                if (coarse.Count == 0 || coarse[coarse.Count - 1] != exposures[index])
                {
                    coarse.Add(exposures[index]);
                }
            }

            return coarse;
        }

        /// <summary>範囲の中で ev の両隣にあり、まだ測っていない露出。</summary>
        public static List<int> GetNeighbors(IReadOnlyList<int> exposures, int ev, ICollection<int> measured)
        {
            List<int> neighbors = new List<int>();
            for (int i = 0; i < exposures.Count; i++)
            {
                bool isNeighbor = Math.Abs(exposures[i] - ev) == 1;
                if (isNeighbor && !measured.Contains(exposures[i]))
                {
                    neighbors.Add(exposures[i]);
                }
            }

            return neighbors;
        }

        /// <summary>HDR の画像に露出を掛け、0〜1 に切り詰めて、sRGB の 8 ビットの画像にする（アルファは 255）。</summary>
        public static DecodedMip Apply(DecodedMip hdr, int ev)
        {
            float[] source = hdr.Hdr ?? throw new ArgumentException("An HDR mip is required.", nameof(hdr));
            int width = hdr.Width;
            int height = hdr.Height;
            float scale = (float)Math.Pow(2.0, ev);
            byte[] rgba = new byte[width * height * 4];
            Parallel.For(0, height, y =>
            {
                int end = (y + 1) * width * 4;
                for (int i = y * width * 4; i < end; i += 4)
                {
                    rgba[i] = Encode(source[i] * scale);
                    rgba[i + 1] = Encode(source[i + 1] * scale);
                    rgba[i + 2] = Encode(source[i + 2] * scale);
                    rgba[i + 3] = 255;
                }
            });
            return new DecodedMip(width, height, rgba);
        }

        /// <summary>
        /// RGBM で符号化された 8 ビットの画像（RGB は sRGB の格納値、A は倍率）を、HDR の値に戻す:
        /// リニア(RGB) × 5^2.2 × A^2.2。アルファは 1 にする。
        /// </summary>
        public static float[] DecodeRgbm(byte[] stored)
        {
            float[] result = new float[stored.Length];
            Parallel.For(0, (stored.Length / 4 / 4096) + 1, chunk =>
            {
                int end = Math.Min(stored.Length, (chunk + 1) * 4096 * 4);
                for (int i = chunk * 4096 * 4; i < end; i += 4)
                {
                    float multiplier = RgbmMultiplierTable[stored[i + 3]];
                    result[i] = SrgbToLinearTable[stored[i]] * multiplier;
                    result[i + 1] = SrgbToLinearTable[stored[i + 1]] * multiplier;
                    result[i + 2] = SrgbToLinearTable[stored[i + 2]] * multiplier;
                    result[i + 3] = 1f;
                }
            });
            return result;
        }

        /// <summary>
        /// 露出ごとの指標を、最悪値の 1 つにまとめる（SSIM は最小、ΔE は最大）。
        /// 一番悪い場所と <see cref="MipColorMetrics.WorstExposure"/> は、部分ごとの SSIM が最小だった露出のもの
        /// （部分ごとの評価が無い小さい mip では、SSIM が最小、それも無ければ平均 ΔE が最大だった露出）。
        /// </summary>
        public static MipColorMetrics Merge(IReadOnlyList<MipColorMetrics> perExposure, IReadOnlyList<int> exposures)
        {
            if (perExposure.Count == 0 || perExposure.Count != exposures.Count)
            {
                throw new ArgumentException("perExposure and exposures must have the same non-zero length.");
            }

            MipColorMetrics first = perExposure[0];
            MipColorMetrics merged = new MipColorMetrics
            {
                MipLevel = first.MipLevel,
                Width = first.Width,
                Height = first.Height,
                SsimWindow = first.SsimWindow,
                TileSize = first.TileSize,
                IsExactMatch = true,
                Psnr = double.PositiveInfinity,
            };
            int worstIndex = 0;
            for (int i = 0; i < perExposure.Count; i++)
            {
                MipColorMetrics m = perExposure[i];
                merged.MeanDeltaE = Math.Max(merged.MeanDeltaE, m.MeanDeltaE);
                merged.P95DeltaE = Math.Max(merged.P95DeltaE, m.P95DeltaE);
                merged.P99DeltaE = Math.Max(merged.P99DeltaE, m.P99DeltaE);
                merged.MaxDeltaE = Math.Max(merged.MaxDeltaE, m.MaxDeltaE);
                merged.IsExactMatch &= m.IsExactMatch;
                merged.Psnr = Math.Min(merged.Psnr, m.Psnr);
                merged.Ssim = Min(merged.Ssim, m.Ssim);
                merged.MinTileSsim = Min(merged.MinTileSsim, m.MinTileSsim);
                merged.MaxTileMeanDeltaE = Max(merged.MaxTileMeanDeltaE, m.MaxTileMeanDeltaE);
                merged.HighEdgeTileCount = Math.Max(merged.HighEdgeTileCount, m.HighEdgeTileCount);
                merged.HighEdgeMinTileSsim = Min(merged.HighEdgeMinTileSsim, m.HighEdgeMinTileSsim);
                merged.HighEdgeMaxTileMeanDeltaE = Max(merged.HighEdgeMaxTileMeanDeltaE, m.HighEdgeMaxTileMeanDeltaE);
                if (i > 0 && IsWorse(m, perExposure[worstIndex]))
                {
                    worstIndex = i;
                }
            }

            merged.WorstTileX = perExposure[worstIndex].WorstTileX;
            merged.WorstTileY = perExposure[worstIndex].WorstTileY;
            merged.WorstExposure = exposures[worstIndex];
            return merged;
        }

        private static bool IsWorse(MipColorMetrics candidate, MipColorMetrics current)
        {
            if (candidate.MinTileSsim.HasValue && current.MinTileSsim.HasValue)
            {
                return candidate.MinTileSsim.Value < current.MinTileSsim.Value;
            }

            if (candidate.Ssim.HasValue && current.Ssim.HasValue)
            {
                return candidate.Ssim.Value < current.Ssim.Value;
            }

            return candidate.MeanDeltaE > current.MeanDeltaE;
        }

        private static double? Min(double? a, double? b)
        {
            if (!a.HasValue || !b.HasValue)
            {
                return a ?? b;
            }

            return Math.Min(a.Value, b.Value);
        }

        private static double? Max(double? a, double? b)
        {
            if (!a.HasValue || !b.HasValue)
            {
                return a ?? b;
            }

            return Math.Max(a.Value, b.Value);
        }

        private static double PercentileLog(long[] histogram, long count, double rate)
        {
            long target = Math.Min(count - 1, (long)(rate * count));
            long accumulated = 0;
            for (int bin = 0; bin < histogram.Length; bin++)
            {
                accumulated += histogram[bin];
                if (accumulated > target)
                {
                    return HistogramMinimumLog + ((bin + 0.5) / HistogramBinsPerStop);
                }
            }

            return HistogramMaximumLog;
        }

        private static int Clamp(int ev)
        {
            return Math.Max(MinimumEv, Math.Min(MaximumEv, ev));
        }

        private static byte Encode(float linear)
        {
            // NaN と負の値は 0、1 以上は 255。
            if (!(linear > 0f))
            {
                return 0;
            }

            return linear >= 1f ? (byte)255 : EncodeTable[(int)((linear * (EncodeTableSize - 1)) + 0.5f)];
        }

        private static byte[] CreateEncodeTable()
        {
            byte[] table = new byte[EncodeTableSize];
            for (int i = 0; i < EncodeTableSize; i++)
            {
                double encoded = ColorSpaceConversion.LinearToSrgb(i / (double)(EncodeTableSize - 1));
                table[i] = (byte)Math.Max(0, Math.Min(255, (int)Math.Round(encoded * 255.0)));
            }

            return table;
        }

        private static float[] CreateSrgbToLinearTable()
        {
            float[] table = new float[256];
            for (int i = 0; i < table.Length; i++)
            {
                table[i] = (float)ColorSpaceConversion.SrgbByteToLinear((byte)i);
            }

            return table;
        }

        private static float[] CreateRgbmMultiplierTable()
        {
            float[] table = new float[256];
            for (int i = 0; i < table.Length; i++)
            {
                table[i] = (float)(RgbmRange * Math.Pow(i / 255.0, RgbmGamma));
            }

            return table;
        }
    }
}
