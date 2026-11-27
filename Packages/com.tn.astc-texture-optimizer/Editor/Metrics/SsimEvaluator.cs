using System;
using System.Threading.Tasks;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// SSIM の計算結果。Map[my * MapWidth + mx] はウィンドウ中心が画素 (mx + Radius, my + Radius) の値。
    /// </summary>
    public sealed class SsimResult
    {
        public SsimResult(double? mean, int window, int mapWidth, int mapHeight, float[] map)
        {
            Mean = mean;
            Window = window;
            MapWidth = mapWidth;
            MapHeight = mapHeight;
            Map = map;
        }

        /// <summary>平均 SSIM。画像が小さくウィンドウを確保できない場合は null（適用不可）。</summary>
        public double? Mean { get; }

        public int Window { get; }

        public int Radius => Window / 2;

        public int MapWidth { get; }

        public int MapHeight { get; }

        public float[] Map { get; }
    }

    /// <summary>
    /// 輝度 SSIM（仕様第6.2節）: Gaussian window 11x11（σ = 1.5）、K1 = 0.01、K2 = 0.03、L = 1。
    /// 分離可能畳み込みで、ウィンドウが画像内に収まる位置（valid）だけを評価する。
    /// 小さい画像ではウィンドウを短辺まで縮め（奇数）、σ も比例させる。3 未満なら適用不可。
    /// </summary>
    public static class SsimEvaluator
    {
        public const int DefaultWindow = 11;
        public const double DefaultSigma = 1.5;
        public const int MinimumWindow = 3;

        private const double C1 = 0.01 * 0.01;
        private const double C2 = 0.03 * 0.03;

        public static int ChooseWindow(int width, int height)
        {
            int window = Math.Min(DefaultWindow, Math.Min(width, height));
            if (window % 2 == 0)
            {
                window--;
            }

            return window;
        }

        public static SsimResult Evaluate(float[] reference, float[] candidate, int width, int height)
        {
            if (reference.Length != width * height || candidate.Length != width * height)
            {
                throw new ArgumentException("Input length does not match width * height.");
            }

            int window = ChooseWindow(width, height);
            if (window < MinimumWindow)
            {
                return new SsimResult(null, window, 0, 0, Array.Empty<float>());
            }

            double[] kernel = CreateKernel(window, DefaultSigma * window / DefaultWindow);
            int mapWidth = width - window + 1;
            int mapHeight = height - window + 1;

            // 水平方向の畳み込み（x, y, x^2, y^2, xy）。
            int horizontalSize = mapWidth * height;
            float[] hx = new float[horizontalSize];
            float[] hy = new float[horizontalSize];
            float[] hxx = new float[horizontalSize];
            float[] hyy = new float[horizontalSize];
            float[] hxy = new float[horizontalSize];
            Parallel.For(0, height, row =>
            {
                int sourceRow = row * width;
                int targetRow = row * mapWidth;
                for (int column = 0; column < mapWidth; column++)
                {
                    double sx = 0;
                    double sy = 0;
                    double sxx = 0;
                    double syy = 0;
                    double sxy = 0;
                    for (int k = 0; k < window; k++)
                    {
                        double weight = kernel[k];
                        double x = reference[sourceRow + column + k];
                        double y = candidate[sourceRow + column + k];
                        sx += weight * x;
                        sy += weight * y;
                        sxx += weight * x * x;
                        syy += weight * y * y;
                        sxy += weight * x * y;
                    }

                    hx[targetRow + column] = (float)sx;
                    hy[targetRow + column] = (float)sy;
                    hxx[targetRow + column] = (float)sxx;
                    hyy[targetRow + column] = (float)syy;
                    hxy[targetRow + column] = (float)sxy;
                }
            });

            // 垂直方向の畳み込みと SSIM マップ。行ごとの部分和を行順に合算して結果を決定的にする。
            float[] map = new float[mapWidth * mapHeight];
            double[] rowSums = new double[mapHeight];
            Parallel.For(0, mapHeight, row =>
            {
                double rowSum = 0;
                for (int column = 0; column < mapWidth; column++)
                {
                    double meanX = 0;
                    double meanY = 0;
                    double meanXX = 0;
                    double meanYY = 0;
                    double meanXY = 0;
                    for (int k = 0; k < window; k++)
                    {
                        double weight = kernel[k];
                        int index = ((row + k) * mapWidth) + column;
                        meanX += weight * hx[index];
                        meanY += weight * hy[index];
                        meanXX += weight * hxx[index];
                        meanYY += weight * hyy[index];
                        meanXY += weight * hxy[index];
                    }

                    double varianceX = meanXX - (meanX * meanX);
                    double varianceY = meanYY - (meanY * meanY);
                    double covariance = meanXY - (meanX * meanY);
                    double numerator = ((2.0 * meanX * meanY) + C1) * ((2.0 * covariance) + C2);
                    double denominator = ((meanX * meanX) + (meanY * meanY) + C1) * (varianceX + varianceY + C2);
                    double ssim = numerator / denominator;
                    map[(row * mapWidth) + column] = (float)ssim;
                    rowSum += ssim;
                }

                rowSums[row] = rowSum;
            });

            double total = 0;
            for (int row = 0; row < mapHeight; row++)
            {
                total += rowSums[row];
            }

            return new SsimResult(total / map.Length, window, mapWidth, mapHeight, map);
        }

        private static double[] CreateKernel(int window, double sigma)
        {
            double[] kernel = new double[window];
            int radius = window / 2;
            double sum = 0;
            for (int i = 0; i < window; i++)
            {
                double distance = i - radius;
                kernel[i] = Math.Exp(-(distance * distance) / (2.0 * sigma * sigma));
                sum += kernel[i];
            }

            for (int i = 0; i < window; i++)
            {
                kernel[i] /= sum;
            }

            return kernel;
        }
    }
}
