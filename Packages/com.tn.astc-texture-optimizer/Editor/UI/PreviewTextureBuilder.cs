using System;
using System.Threading.Tasks;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 比較ペインの表示用テクスチャを作る（mip なし・事前リサイズなし）。左右に同じ条件を適用するため、同じ引数で呼ぶこと。
    /// 作成したテクスチャは呼び出し側が DestroyImmediate で破棄する。
    /// </summary>
    public static class PreviewTextureBuilder
    {
        private const int CheckerSize = 8;
        private const byte CheckerLight = 204;
        private const byte CheckerDark = 153;

        /// <summary>
        /// RGB はアルファを背景に合成して不透明にする（線形空間でブレンド）。単一チャンネルは格納値をそのまま灰色で表示する。
        /// RGB の表示テクスチャは元の色空間（sRGB/Linear）に合わせる。
        /// </summary>
        public static Texture2D BuildDisplay(DecodedMip mip, bool isSrgb, PreviewChannel channel, PreviewBackground background, PreviewFilter filter)
        {
            byte[] source = mip.Rgba32;
            byte[] pixels = new byte[source.Length];
            bool isRgb = channel == PreviewChannel.Rgb;
            int width = mip.Width;

            Parallel.For(0, mip.Height, row =>
            {
                for (int column = 0; column < width; column++)
                {
                    int offset = ((row * width) + column) * 4;
                    if (isRgb)
                    {
                        byte backgroundValue = GetBackground(background, column, row);
                        CompositeOnBackground(source, pixels, offset, backgroundValue, isSrgb);
                    }
                    else
                    {
                        byte value = source[offset + ChannelIndex(channel)];
                        pixels[offset] = value;
                        pixels[offset + 1] = value;
                        pixels[offset + 2] = value;
                        pixels[offset + 3] = 255;
                    }
                }
            });

            bool isLinearTexture = !isRgb || !isSrgb;
            return CreateTexture(mip.Width, mip.Height, pixels, isLinearTexture, filter);
        }

        /// <summary>
        /// 左右の差分ヒートマップ（ΔE2000。アルファ付きは中間灰に合成して比較）。
        /// 0 = 黒、1 = 青、2 = 緑、3 = 黄、5 以上 = 赤。
        /// </summary>
        public static Texture2D BuildHeatmap(DecodedMip a, DecodedMip b, PreviewFilter filter)
        {
            if (a.Width != b.Width || a.Height != b.Height)
            {
                throw new ArgumentException("寸法が異なる画像の差分は作れない。");
            }

            PreparedColorImage preparedA = PreparedColorImage.FromComposite(a, 128);
            PreparedColorImage preparedB = PreparedColorImage.FromComposite(b, 128);
            byte[] pixels = new byte[a.Rgba32.Length];
            int width = a.Width;

            Parallel.For(0, a.Height, row =>
            {
                for (int column = 0; column < width; column++)
                {
                    int index = (row * width) + column;
                    double deltaE = DeltaE2000.Compute(
                        preparedA.Lightness[index], preparedA.A[index], preparedA.B[index],
                        preparedB.Lightness[index], preparedB.A[index], preparedB.B[index]);
                    Color32 color = HeatColor(deltaE);
                    int offset = index * 4;
                    pixels[offset] = color.r;
                    pixels[offset + 1] = color.g;
                    pixels[offset + 2] = color.b;
                    pixels[offset + 3] = 255;
                }
            });

            return CreateTexture(a.Width, a.Height, pixels, false, filter);
        }

        public static Color32 HeatColor(double deltaE)
        {
            Color[] stops = { Color.black, Color.blue, Color.green, Color.yellow, Color.red };
            double[] positions = { 0, 1, 2, 3, 5 };
            if (deltaE >= positions[positions.Length - 1])
            {
                return stops[stops.Length - 1];
            }

            for (int i = 1; i < positions.Length; i++)
            {
                if (deltaE <= positions[i])
                {
                    float t = (float)((deltaE - positions[i - 1]) / (positions[i] - positions[i - 1]));
                    return Color.Lerp(stops[i - 1], stops[i], t);
                }
            }

            return stops[stops.Length - 1];
        }

        private static void CompositeOnBackground(byte[] source, byte[] target, int offset, byte background, bool isSrgb)
        {
            byte alpha = source[offset + 3];
            if (alpha == 255)
            {
                target[offset] = source[offset];
                target[offset + 1] = source[offset + 1];
                target[offset + 2] = source[offset + 2];
                target[offset + 3] = 255;
                return;
            }

            double a = alpha / 255.0;
            for (int c = 0; c < 3; c++)
            {
                double value;
                if (isSrgb)
                {
                    double linear = (ColorSpaceConversion.SrgbByteToLinear(source[offset + c]) * a) + (ColorSpaceConversion.SrgbByteToLinear(background) * (1.0 - a));
                    value = ColorSpaceConversion.LinearToSrgb(linear);
                }
                else
                {
                    value = ((source[offset + c] / 255.0) * a) + ((background / 255.0) * (1.0 - a));
                }

                target[offset + c] = (byte)Math.Round(Math.Max(0.0, Math.Min(1.0, value)) * 255.0);
            }

            target[offset + 3] = 255;
        }

        private static byte GetBackground(PreviewBackground background, int column, int row)
        {
            switch (background)
            {
                case PreviewBackground.Black:
                    return 0;
                case PreviewBackground.White:
                    return 255;
                case PreviewBackground.Gray:
                    return 128;
                default:
                    bool isLight = ((column / CheckerSize) + (row / CheckerSize)) % 2 == 0;
                    return isLight ? CheckerLight : CheckerDark;
            }
        }

        private static int ChannelIndex(PreviewChannel channel)
        {
            switch (channel)
            {
                case PreviewChannel.Red:
                    return 0;
                case PreviewChannel.Green:
                    return 1;
                case PreviewChannel.Blue:
                    return 2;
                default:
                    return 3;
            }
        }

        private static Texture2D CreateTexture(int width, int height, byte[] pixels, bool isLinear, PreviewFilter filter)
        {
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false, isLinear)
            {
                name = "AstcOptimizerPreview",
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = filter == PreviewFilter.Point ? FilterMode.Point : FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixelData(pixels, 0);
            texture.Apply(false, false);
            return texture;
        }
    }
}
