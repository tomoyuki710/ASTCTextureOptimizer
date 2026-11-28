using System;
using System.Threading.Tasks;
using UnityEditor;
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

        /// <summary>差分の色の段階（<see cref="HeatColor"/> の入力）の最大値。これ以上は赤。</summary>
        private const double HeatScaleMax = 5.0;

        /// <summary>法線の差分で赤になる角度（度）。</summary>
        private const double NormalHeatMaxAngle = 10.0;

        /// <summary>データ用テクスチャの差分で赤になる誤差（0..1）。</summary>
        private const double ChannelHeatMaxError = 0.1;

        /// <summary>
        /// 背景（Checker など）を使う用途か。アルファを透明さとして扱うのは、アルファ付きの色だけ。
        /// 色（アルファ無し）はアルファがすべて不透明なので背景は見えない。法線マップ・データ用テクスチャのアルファはデータなので、背景と重ねない。
        /// </summary>
        public static bool UsesBackground(TextureUsage usage)
        {
            return usage == TextureUsage.ColorWithAlpha;
        }

        /// <summary>
        /// RGB は、背景を使う用途（<see cref="UsesBackground"/>）ならアルファを背景に合成して不透明にする（線形空間でブレンド）。
        /// それ以外の用途は、アルファを使わずに RGB をそのまま表示する。単一チャンネルは格納値をそのまま灰色で表示する。
        /// RGB の表示テクスチャは元の色空間（sRGB/Linear）に合わせる。
        /// 法線（<see cref="PreviewChannel.Normal"/>）は、法線マップのときだけ復号した法線を n×0.5+0.5 の色で表示する（左右とも同じ復号）。
        /// </summary>
        public static Texture2D BuildDisplay(DecodedMip mip, bool isSrgb, PreviewChannel channel, PreviewBackground background, PreviewFilter filter, TextureUsage usage = TextureUsage.Color, NormalMapEncoding normalEncoding = NormalMapEncoding.DXT5nm)
        {
            if (channel == PreviewChannel.Normal && usage == TextureUsage.NormalMap)
            {
                byte[] normalPixels = NormalDecoding.ToDisplayRgba(NormalDecoding.Decode(mip, normalEncoding));
                return CreateTexture(mip.Width, mip.Height, normalPixels, true, filter);
            }

            if (channel == PreviewChannel.Normal)
            {
                channel = PreviewChannel.Rgb;
            }

            byte[] source = mip.Rgba32;
            byte[] pixels = new byte[source.Length];
            bool isRgb = channel == PreviewChannel.Rgb;
            bool isComposite = isRgb && UsesBackground(usage);
            int width = mip.Width;

            Parallel.For(0, mip.Height, row =>
            {
                for (int column = 0; column < width; column++)
                {
                    int offset = ((row * width) + column) * 4;
                    if (isComposite)
                    {
                        byte backgroundValue = GetBackground(background, column, row);
                        CompositeOnBackground(source, pixels, offset, backgroundValue, isSrgb);
                    }
                    else if (isRgb)
                    {
                        pixels[offset] = source[offset];
                        pixels[offset + 1] = source[offset + 1];
                        pixels[offset + 2] = source[offset + 2];
                        pixels[offset + 3] = 255;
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
        /// 左右の差分ヒートマップ。用途ごとに判定と同じ量で色分けする（黒 = 同じ → 青 → 緑 → 黄 → 赤 = 大きく違う）。
        /// 色: ΔE2000（アルファ付きは中間灰に合成して比較。5 以上で赤）。法線マップ: 法線の角度差（10 度以上で赤）。
        /// データ用テクスチャ: R・G・B・A の格納値の誤差の最大（0.1 以上で赤）。
        /// </summary>
        public static Texture2D BuildHeatmap(DecodedMip a, DecodedMip b, PreviewFilter filter, TextureUsage usage = TextureUsage.Color, NormalMapEncoding normalEncoding = NormalMapEncoding.DXT5nm)
        {
            if (a.Width != b.Width || a.Height != b.Height)
            {
                throw new ArgumentException(Loc.T("寸法が異なる画像の差分は作れない。", "Cannot create a diff of images with different sizes."));
            }

            if (usage == TextureUsage.NormalMap)
            {
                float[] angles = NormalMetrics.ComputeAngles(NormalDecoding.Decode(a, normalEncoding), NormalDecoding.Decode(b, normalEncoding), out _);
                return BuildScaledHeatmap(a.Width, a.Height, index => angles[index] / NormalHeatMaxAngle, filter);
            }

            if (usage == TextureUsage.LinearData)
            {
                byte[] rgbaA = a.Rgba32;
                byte[] rgbaB = b.Rgba32;
                return BuildScaledHeatmap(a.Width, a.Height, index => MaxChannelError(rgbaA, rgbaB, index * 4) / ChannelHeatMaxError, filter);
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

        /// <param name="normalized">画素の差を 0..1（1 で赤）にする関数。</param>
        private static Texture2D BuildScaledHeatmap(int width, int height, Func<int, double> normalized, PreviewFilter filter)
        {
            byte[] pixels = new byte[width * height * 4];
            Parallel.For(0, height, row =>
            {
                for (int column = 0; column < width; column++)
                {
                    int index = (row * width) + column;
                    Color32 color = HeatColor(normalized(index) * HeatScaleMax);
                    int offset = index * 4;
                    pixels[offset] = color.r;
                    pixels[offset + 1] = color.g;
                    pixels[offset + 2] = color.b;
                    pixels[offset + 3] = 255;
                }
            });

            return CreateTexture(width, height, pixels, false, filter);
        }

        private static double MaxChannelError(byte[] a, byte[] b, int offset)
        {
            int max = 0;
            for (int c = 0; c < 4; c++)
            {
                max = Math.Max(max, Math.Abs(a[offset + c] - b[offset + c]));
            }

            return max / 255.0;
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
