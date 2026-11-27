using System;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// sRGB / 線形 RGB / CIE XYZ（D65）/ CIELAB の変換（仕様第6.2節）。
    /// </summary>
    public static class ColorSpaceConversion
    {
        // D65 基準白（Y = 1 に正規化）。
        private const double WhiteX = 0.95047;
        private const double WhiteY = 1.0;
        private const double WhiteZ = 1.08883;

        private const double Epsilon = 216.0 / 24389.0;
        private const double Kappa = 24389.0 / 27.0;

        private static readonly double[] SrgbByteToLinearTable = BuildSrgbByteToLinearTable();

        public static double SrgbByteToLinear(byte value)
        {
            return SrgbByteToLinearTable[value];
        }

        public static double SrgbToLinear(double encoded)
        {
            if (encoded <= 0.04045)
            {
                return encoded / 12.92;
            }

            return Math.Pow((encoded + 0.055) / 1.055, 2.4);
        }

        public static double LinearToSrgb(double linear)
        {
            if (linear <= 0.0031308)
            {
                return linear * 12.92;
            }

            return (1.055 * Math.Pow(linear, 1.0 / 2.4)) - 0.055;
        }

        /// <summary>sRGB エンコード値（0..1）の知覚寄り輝度 Y'（Rec.709 係数）。</summary>
        public static double SrgbLuma(double red, double green, double blue)
        {
            return (0.2126 * red) + (0.7152 * green) + (0.0722 * blue);
        }

        /// <summary>線形 sRGB（0..1）→ CIELAB（D65）。</summary>
        public static void LinearRgbToLab(double red, double green, double blue, out double lightness, out double a, out double b)
        {
            double x = (0.4124564 * red) + (0.3575761 * green) + (0.1804375 * blue);
            double y = (0.2126729 * red) + (0.7151522 * green) + (0.0721750 * blue);
            double z = (0.0193339 * red) + (0.1191920 * green) + (0.9503041 * blue);

            double fx = LabCompand(x / WhiteX);
            double fy = LabCompand(y / WhiteY);
            double fz = LabCompand(z / WhiteZ);

            lightness = (116.0 * fy) - 16.0;
            a = 500.0 * (fx - fy);
            b = 200.0 * (fy - fz);
        }

        private static double LabCompand(double t)
        {
            if (t > Epsilon)
            {
                return Math.Pow(t, 1.0 / 3.0);
            }

            return ((Kappa * t) + 16.0) / 116.0;
        }

        private static double[] BuildSrgbByteToLinearTable()
        {
            double[] table = new double[256];
            for (int i = 0; i < table.Length; i++)
            {
                table[i] = SrgbToLinear(i / 255.0);
            }

            return table;
        }
    }
}
