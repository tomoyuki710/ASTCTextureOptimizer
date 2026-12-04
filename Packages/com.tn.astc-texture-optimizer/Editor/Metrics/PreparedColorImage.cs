using System;
using System.Threading.Tasks;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 色指標の計算用に前処理した 1 mip（CIELAB、輝度 Y'、sRGB エンコード値）。
    /// 参照は候補ごとに再計算しないよう一度だけ作成して使い回す。
    /// </summary>
    public sealed class PreparedColorImage
    {
        private float[] _gradient;
        private SummedAreaTable _gradientTable;

        private PreparedColorImage(int width, int height)
        {
            Width = width;
            Height = height;
            int count = width * height;
            Lightness = new float[count];
            A = new float[count];
            B = new float[count];
            Luma = new float[count];
            Red = new float[count];
            Green = new float[count];
            Blue = new float[count];
        }

        public int Width { get; }

        public int Height { get; }

        public float[] Lightness { get; }

        public float[] A { get; }

        public float[] B { get; }

        /// <summary>sRGB エンコード値の輝度 Y'（0..1）。SSIM に使う。</summary>
        public float[] Luma { get; }

        /// <summary>sRGB エンコード値（0..1）。PSNR に使う。</summary>
        public float[] Red { get; }

        public float[] Green { get; }

        public float[] Blue { get; }

        /// <summary>不透明として扱う（アルファは無視）。</summary>
        public static PreparedColorImage FromOpaque(DecodedMip mip)
        {
            PreparedColorImage image = new PreparedColorImage(mip.Width, mip.Height);
            byte[] rgba = mip.Rgba32;
            MetricsProfiling.PrepareColor.Begin();
            Parallel.For(0, mip.Height, row =>
            {
                for (int column = 0; column < mip.Width; column++)
                {
                    int index = (row * mip.Width) + column;
                    int offset = index * 4;
                    image.Store(
                        index,
                        rgba[offset] / 255.0,
                        rgba[offset + 1] / 255.0,
                        rgba[offset + 2] / 255.0,
                        ColorSpaceConversion.SrgbByteToLinear(rgba[offset]),
                        ColorSpaceConversion.SrgbByteToLinear(rgba[offset + 1]),
                        ColorSpaceConversion.SrgbByteToLinear(rgba[offset + 2]));
                }
            });

            MetricsProfiling.PrepareColor.End();
            return image;
        }

        /// <summary>
        /// 単色背景にアルファ合成した結果（線形空間でブレンド: c * a + bg * (1 - a)）。
        /// 透明部分の RGB は合成結果に寄与しないため、それだけで差が出ることはない。
        /// </summary>
        public static PreparedColorImage FromComposite(DecodedMip mip, byte backgroundSrgb)
        {
            PreparedColorImage image = new PreparedColorImage(mip.Width, mip.Height);
            byte[] rgba = mip.Rgba32;
            double background = ColorSpaceConversion.SrgbByteToLinear(backgroundSrgb);
            MetricsProfiling.PrepareColor.Begin();
            Parallel.For(0, mip.Height, row =>
            {
                for (int column = 0; column < mip.Width; column++)
                {
                    int index = (row * mip.Width) + column;
                    int offset = index * 4;
                    double alpha = rgba[offset + 3] / 255.0;
                    double inverse = 1.0 - alpha;
                    double red = (ColorSpaceConversion.SrgbByteToLinear(rgba[offset]) * alpha) + (background * inverse);
                    double green = (ColorSpaceConversion.SrgbByteToLinear(rgba[offset + 1]) * alpha) + (background * inverse);
                    double blue = (ColorSpaceConversion.SrgbByteToLinear(rgba[offset + 2]) * alpha) + (background * inverse);
                    image.Store(
                        index,
                        ColorSpaceConversion.LinearToSrgb(red),
                        ColorSpaceConversion.LinearToSrgb(green),
                        ColorSpaceConversion.LinearToSrgb(blue),
                        red,
                        green,
                        blue);
                }
            });

            MetricsProfiling.PrepareColor.End();
            return image;
        }

        /// <summary>
        /// 1 画素だけを、単色背景にアルファ合成して CIELAB にする。<see cref="FromComposite"/> が配列に入れる値と同じ（float に丸めた値）。
        /// 画像全体の配列を作らずに色の差だけを求めるとき（差分ヒートマップ）に使う。
        /// </summary>
        /// <param name="offset">画素の先頭（R）の位置。</param>
        /// <param name="backgroundLinear">背景の線形の値（<see cref="ColorSpaceConversion.SrgbByteToLinear"/>）。</param>
        public static void ComputeCompositeLab(byte[] rgba, int offset, double backgroundLinear, out float lightness, out float a, out float b)
        {
            double alpha = rgba[offset + 3] / 255.0;
            double inverse = 1.0 - alpha;
            double red = (ColorSpaceConversion.SrgbByteToLinear(rgba[offset]) * alpha) + (backgroundLinear * inverse);
            double green = (ColorSpaceConversion.SrgbByteToLinear(rgba[offset + 1]) * alpha) + (backgroundLinear * inverse);
            double blue = (ColorSpaceConversion.SrgbByteToLinear(rgba[offset + 2]) * alpha) + (backgroundLinear * inverse);
            ColorSpaceConversion.LinearRgbToLab(red, green, blue, out double labLightness, out double labA, out double labB);
            lightness = (float)labLightness;
            a = (float)labA;
            b = (float)labB;
        }

        /// <summary>輝度の勾配 |dx| + |dy|（前進差分、端は 0）。高エッジタイルの検出に使う。</summary>
        public float[] GetGradient()
        {
            if (_gradient != null)
            {
                return _gradient;
            }

            MetricsProfiling.Gradient.Begin();
            float[] gradient = new float[Width * Height];
            int width = Width;
            int height = Height;
            float[] luma = Luma;
            Parallel.For(0, height, row =>
            {
                for (int column = 0; column < width; column++)
                {
                    int index = (row * width) + column;
                    float dx = column + 1 < width ? Math.Abs(luma[index + 1] - luma[index]) : 0f;
                    float dy = row + 1 < height ? Math.Abs(luma[index + width] - luma[index]) : 0f;
                    gradient[index] = dx + dy;
                }
            });

            _gradient = gradient;
            MetricsProfiling.Gradient.End();
            return _gradient;
        }

        /// <summary>勾配の合計テーブル。この画像だけで決まるので、最初の 1 回だけ作って使い回す。</summary>
        public SummedAreaTable GetGradientTable()
        {
            if (_gradientTable == null)
            {
                _gradientTable = new SummedAreaTable(GetGradient(), Width, Height);
            }

            return _gradientTable;
        }

        private void Store(int index, double encodedRed, double encodedGreen, double encodedBlue, double linearRed, double linearGreen, double linearBlue)
        {
            ColorSpaceConversion.LinearRgbToLab(linearRed, linearGreen, linearBlue, out double lightness, out double a, out double b);
            Lightness[index] = (float)lightness;
            A[index] = (float)a;
            B[index] = (float)b;
            Red[index] = (float)encodedRed;
            Green[index] = (float)encodedGreen;
            Blue[index] = (float)encodedBlue;
            Luma[index] = (float)ColorSpaceConversion.SrgbLuma(encodedRed, encodedGreen, encodedBlue);
        }
    }
}
