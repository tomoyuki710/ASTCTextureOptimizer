using System;
using System.Threading.Tasks;
using UnityEditor;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>復号した法線（単位ベクトル。復号できない画素は <see cref="IsValid"/> が false）。</summary>
    public sealed class DecodedNormals
    {
        public DecodedNormals(int width, int height, float[] vectors, bool[] isValid, int invalidCount)
        {
            Width = width;
            Height = height;
            Vectors = vectors;
            IsValid = isValid;
            InvalidCount = invalidCount;
        }

        public int Width { get; }

        public int Height { get; }

        /// <summary>画素ごとの (x, y, z)。長さは Width * Height * 3。</summary>
        public float[] Vectors { get; }

        public bool[] IsValid { get; }

        public int InvalidCount { get; }
    }

    /// <summary>
    /// 法線マップの復号（仕様第6.3節: Android の Normal Map Encoding と実際のサンプリング規約に合わせ、参照・候補を同じ復号で評価する）。
    /// </summary>
    public static class NormalDecoding
    {
        private const float MinimumLength = 1e-6f;

        /// <summary>
        /// 格納値を法線に戻す。
        /// DXT5nm: URP の UnpackNormalAG（ShaderLibrary/Packing.hlsl）と同じく x = A×2−1、y = G×2−1、z = √(1 − saturate(x²+y²))。
        /// XYZ: rgb×2−1。どちらも最後に単位ベクトルにする。
        /// </summary>
        public static DecodedNormals Decode(DecodedMip mip, NormalMapEncoding encoding)
        {
            int width = mip.Width;
            int height = mip.Height;
            int count = width * height;
            byte[] rgba = mip.Rgba32;
            float[] vectors = new float[count * 3];
            bool[] isValid = new bool[count];
            int[] rowInvalidCounts = new int[height];
            Parallel.For(0, height, row =>
            {
                int rowInvalidCount = 0;
                int rowEnd = (row + 1) * width;
                for (int i = row * width; i < rowEnd; i++)
                {
                    int offset = i * 4;
                    float x;
                    float y;
                    float z;
                    if (encoding == NormalMapEncoding.DXT5nm)
                    {
                        x = (rgba[offset + 3] / 255f * 2f) - 1f;
                        y = (rgba[offset + 1] / 255f * 2f) - 1f;
                        float lengthSquared = Math.Min(1f, (x * x) + (y * y));
                        z = (float)Math.Sqrt(1f - lengthSquared);
                    }
                    else
                    {
                        x = (rgba[offset] / 255f * 2f) - 1f;
                        y = (rgba[offset + 1] / 255f * 2f) - 1f;
                        z = (rgba[offset + 2] / 255f * 2f) - 1f;
                    }

                    float length = (float)Math.Sqrt((x * x) + (y * y) + (z * z));
                    if (length < MinimumLength)
                    {
                        rowInvalidCount++;
                        continue;
                    }

                    isValid[i] = true;
                    vectors[i * 3] = x / length;
                    vectors[(i * 3) + 1] = y / length;
                    vectors[(i * 3) + 2] = z / length;
                }

                rowInvalidCounts[row] = rowInvalidCount;
            });

            int invalidCount = 0;
            foreach (int rowInvalidCount in rowInvalidCounts)
            {
                invalidCount += rowInvalidCount;
            }

            return new DecodedNormals(width, height, vectors, isValid, invalidCount);
        }

        /// <summary>
        /// 参照（非圧縮インポート結果）の並びが、想定した規約どおりか確かめる。違えば理由を返し、合っていれば null。
        /// DXT5nm では Unity が非圧縮の法線を (1, y, y, x) に並べ替えるので、R はすべて 255 になる（Phase 1 の実測）。
        /// </summary>
        public static LocText CheckReferenceLayout(DecodedMip mip, NormalMapEncoding encoding)
        {
            if (encoding != NormalMapEncoding.DXT5nm)
            {
                return null;
            }

            byte[] rgba = mip.Rgba32;
            for (int i = 0; i < rgba.Length; i += 4)
            {
                if (rgba[i] != 255)
                {
                    return Loc.Text(
                        "法線マップの非圧縮版の並びが想定と違う（DXT5nm では R がすべて 255 になるはず）ため、法線として正しく評価できない",
                        "The channel layout of the uncompressed normal map differs from the expected one (with DXT5nm, R should always be 255), so it cannot be evaluated correctly as normals");
                }
            }

            return null;
        }

        /// <summary>法線を表示用の色（n×0.5+0.5）にする。復号できない画素は黒。</summary>
        public static byte[] ToDisplayRgba(DecodedNormals normals)
        {
            int count = normals.Width * normals.Height;
            byte[] rgba = new byte[count * 4];
            for (int i = 0; i < count; i++)
            {
                rgba[(i * 4) + 3] = 255;
                if (!normals.IsValid[i])
                {
                    continue;
                }

                for (int c = 0; c < 3; c++)
                {
                    float value = (normals.Vectors[(i * 3) + c] * 0.5f) + 0.5f;
                    rgba[(i * 4) + c] = (byte)Math.Round(Math.Max(0f, Math.Min(1f, value)) * 255f);
                }
            }

            return rgba;
        }
    }

    /// <summary>1 mip の法線の指標（仕様第6.3節: 正規化した法線の角度差の平均・p95・p99・局所最大）。</summary>
    public static class NormalMetrics
    {
        /// <summary>角度のヒストグラムの細かさ（1 度あたりの区間数）。百分位はこの精度で求める。</summary>
        private const int BinsPerDegree = 100;

        private const int BinCount = (180 * BinsPerDegree) + 1;

        public static MipNormalMetrics Evaluate(DecodedNormals reference, DecodedNormals candidate, int mipLevel, MetricsParameters parameters)
        {
            if (reference.Width != candidate.Width || reference.Height != candidate.Height)
            {
                throw new ArgumentException("Reference and candidate dimensions differ.");
            }

            int width = reference.Width;
            int height = reference.Height;
            int count = width * height;
            float[] angles = ComputeAngles(reference, candidate, out int invalidCount);

            long[] histogram = new long[BinCount];
            double sum = 0;
            double max = 0;
            long validCount = 0;
            for (int i = 0; i < count; i++)
            {
                bool isValid = reference.IsValid[i] && candidate.IsValid[i];
                if (!isValid)
                {
                    continue;
                }

                double angle = angles[i];
                validCount++;
                sum += angle;
                max = Math.Max(max, angle);
                histogram[Math.Min(BinCount - 1, (int)Math.Round(angle * BinsPerDegree))]++;
            }

            MipNormalMetrics metrics = new MipNormalMetrics
            {
                MipLevel = mipLevel,
                Width = width,
                Height = height,
                MeanAngle = validCount > 0 ? sum / validCount : 0,
                P95Angle = Percentile(histogram, validCount, 0.95),
                P99Angle = Percentile(histogram, validCount, 0.99),
                MaxAngle = max,
                InvalidPixelCount = invalidCount,
            };

            int tileSize = TileLayout.ChooseTileSize(width, height, parameters);
            metrics.TileSize = tileSize;
            if (tileSize <= 0)
            {
                return metrics;
            }

            SummedAreaTable table = new SummedAreaTable(angles, width, height);
            foreach (int ty in TileLayout.GetStarts(height, tileSize))
            {
                foreach (int tx in TileLayout.GetStarts(width, tileSize))
                {
                    double tileMean = table.Mean(tx, ty, tx + tileSize, ty + tileSize) ?? 0;
                    if (!metrics.MaxTileMeanAngle.HasValue || tileMean > metrics.MaxTileMeanAngle.Value)
                    {
                        metrics.MaxTileMeanAngle = tileMean;
                        metrics.WorstTileX = tx;
                        metrics.WorstTileY = ty;
                    }
                }
            }

            return metrics;
        }

        /// <summary>
        /// 画素ごとの角度差（度）。小さい角度でも誤差が出ないよう acos ではなく atan2(|a×b|, a·b) で求める
        /// （同じ向きなら厳密に 0）。どちらかが復号できない画素は 0 として扱い、数を invalidCount に返す。
        /// </summary>
        public static float[] ComputeAngles(DecodedNormals reference, DecodedNormals candidate, out int invalidCount)
        {
            int width = reference.Width;
            int height = reference.Height;
            float[] angles = new float[width * height];
            int[] rowInvalidCounts = new int[height];
            Parallel.For(0, height, row =>
            {
                int rowInvalidCount = 0;
                int rowEnd = (row + 1) * width;
                for (int i = row * width; i < rowEnd; i++)
                {
                    bool isValid = reference.IsValid[i] && candidate.IsValid[i];
                    if (!isValid)
                    {
                        rowInvalidCount++;
                        continue;
                    }

                    angles[i] = (float)Angle(reference.Vectors, candidate.Vectors, i * 3);
                }

                rowInvalidCounts[row] = rowInvalidCount;
            });

            invalidCount = 0;
            foreach (int rowInvalidCount in rowInvalidCounts)
            {
                invalidCount += rowInvalidCount;
            }

            return angles;
        }

        private static double Angle(float[] a, float[] b, int offset)
        {
            double ax = a[offset];
            double ay = a[offset + 1];
            double az = a[offset + 2];
            double bx = b[offset];
            double by = b[offset + 1];
            double bz = b[offset + 2];
            double crossX = (ay * bz) - (az * by);
            double crossY = (az * bx) - (ax * bz);
            double crossZ = (ax * by) - (ay * bx);
            double cross = Math.Sqrt((crossX * crossX) + (crossY * crossY) + (crossZ * crossZ));
            double dot = (ax * bx) + (ay * by) + (az * bz);
            return Math.Atan2(cross, dot) * 180.0 / Math.PI;
        }

        private static double Percentile(long[] histogram, long total, double percentile)
        {
            if (total == 0)
            {
                return 0;
            }

            long rank = Math.Max(1, (long)Math.Ceiling(percentile * total));
            long cumulative = 0;
            for (int i = 0; i < histogram.Length; i++)
            {
                cumulative += histogram[i];
                if (cumulative >= rank)
                {
                    return i / (double)BinsPerDegree;
                }
            }

            return 180.0;
        }
    }
}
