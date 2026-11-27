using System;
using System.Collections.Generic;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 固定分解能のヒストグラムによるパーセンタイル（nearest-rank）。
    /// 値を分解能の上端に切り上げて集計するため、結果は最大で分解能 1 つ分だけ大きい（安全側）。
    /// </summary>
    public sealed class PercentileHistogram
    {
        private readonly long[] _counts;
        private readonly double _resolution;
        private long _total;

        public PercentileHistogram(double resolution, double maximum)
        {
            _resolution = resolution;
            _counts = new long[(int)Math.Ceiling(maximum / resolution) + 1];
        }

        public void Add(double value)
        {
            int index = (int)Math.Ceiling((value / _resolution) - 1e-9);
            index = Math.Max(0, Math.Min(_counts.Length - 1, index));
            _counts[index]++;
            _total++;
        }

        /// <param name="percentile">0..1（例: 0.99）。</param>
        public double GetPercentile(double percentile)
        {
            if (_total == 0)
            {
                return 0;
            }

            long rank = Math.Max(1, (long)Math.Ceiling(percentile * _total));
            long cumulative = 0;
            for (int i = 0; i < _counts.Length; i++)
            {
                cumulative += _counts[i];
                if (cumulative >= rank)
                {
                    return i * _resolution;
                }
            }

            return (_counts.Length - 1) * _resolution;
        }
    }

    /// <summary>
    /// 合計テーブル（integral image）。タイル内の平均を O(1) で求める。
    /// </summary>
    public sealed class SummedAreaTable
    {
        private readonly double[] _table;
        private readonly int _stride;

        public SummedAreaTable(float[] values, int width, int height)
        {
            Width = width;
            Height = height;
            _stride = width + 1;
            _table = new double[_stride * (height + 1)];
            for (int y = 0; y < height; y++)
            {
                double rowSum = 0;
                for (int x = 0; x < width; x++)
                {
                    rowSum += values[(y * width) + x];
                    _table[((y + 1) * _stride) + x + 1] = _table[(y * _stride) + x + 1] + rowSum;
                }
            }
        }

        public int Width { get; }

        public int Height { get; }

        /// <summary>[x0, x1) x [y0, y1) の平均。範囲は内部でクランプし、空なら null。</summary>
        public double? Mean(int x0, int y0, int x1, int y1)
        {
            x0 = Math.Max(0, x0);
            y0 = Math.Max(0, y0);
            x1 = Math.Min(Width, x1);
            y1 = Math.Min(Height, y1);
            if (x1 <= x0 || y1 <= y0)
            {
                return null;
            }

            double sum = _table[(y1 * _stride) + x1] - _table[(y0 * _stride) + x1] - _table[(y1 * _stride) + x0] + _table[(y0 * _stride) + x0];
            return sum / ((x1 - x0) * (double)(y1 - y0));
        }
    }

    /// <summary>
    /// 局所評価用の重複タイル（stride = タイル / 2）。最後のタイルは画像端に揃え、全域を覆う。
    /// </summary>
    public static class TileLayout
    {
        public static int ChooseTileSize(int width, int height, MetricsParameters parameters)
        {
            int shortSide = Math.Min(width, height);
            if (shortSide >= parameters.LargeTileMinimumSide)
            {
                return parameters.LargeTileSize;
            }

            if (shortSide >= parameters.SmallTileMinimumSide)
            {
                return parameters.SmallTileSize;
            }

            return 0;
        }

        public static List<int> GetStarts(int length, int tileSize)
        {
            List<int> starts = new List<int>();
            if (tileSize <= 0 || length < tileSize)
            {
                return starts;
            }

            int stride = Math.Max(1, tileSize / 2);
            for (int start = 0; start + tileSize <= length; start += stride)
            {
                starts.Add(start);
            }

            int last = length - tileSize;
            if (starts[starts.Count - 1] != last)
            {
                starts.Add(last);
            }

            return starts;
        }
    }
}
