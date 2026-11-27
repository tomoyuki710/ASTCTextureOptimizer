using System;
using AstcTextureOptimizer.Editor;

namespace AstcOptimizerDev.Tests
{
    /// <summary>テスト用の DecodedMip を生成するヘルパー。</summary>
    internal static class TestImages
    {
        public static DecodedMip Create(int width, int height, Func<int, int, (byte r, byte g, byte b, byte a)> pixel)
        {
            byte[] rgba = new byte[width * height * 4];
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    (byte r, byte g, byte b, byte a) = pixel(x, y);
                    int offset = ((y * width) + x) * 4;
                    rgba[offset] = r;
                    rgba[offset + 1] = g;
                    rgba[offset + 2] = b;
                    rgba[offset + 3] = a;
                }
            }

            return new DecodedMip(width, height, rgba);
        }

        public static DecodedMip Solid(int width, int height, byte r, byte g, byte b, byte a = 255)
        {
            return Create(width, height, (x, y) => (r, g, b, a));
        }

        /// <summary>決定的なノイズ + グラデーション。</summary>
        public static DecodedMip Textured(int width, int height)
        {
            return Create(width, height, (x, y) =>
            {
                int noise = Hash(x, y) % 64;
                return ((byte)((x * 255 / Math.Max(1, width - 1) + noise) / 2 + 32),
                        (byte)((y * 255 / Math.Max(1, height - 1) + noise) / 2 + 32),
                        (byte)(128 + noise),
                        255);
            });
        }

        public static DecodedMip Modify(DecodedMip source, Func<int, int, byte[], int, bool> modifier)
        {
            byte[] rgba = (byte[])source.Rgba32.Clone();
            for (int y = 0; y < source.Height; y++)
            {
                for (int x = 0; x < source.Width; x++)
                {
                    modifier(x, y, rgba, ((y * source.Width) + x) * 4);
                }
            }

            return new DecodedMip(source.Width, source.Height, rgba);
        }

        private static int Hash(int x, int y)
        {
            unchecked
            {
                uint h = (uint)((x * 374761393) + (y * 668265263));
                h = (h ^ (h >> 13)) * 1274126177u;
                return (int)((h ^ (h >> 16)) & 0x7FFFFFFF);
            }
        }
    }
}
