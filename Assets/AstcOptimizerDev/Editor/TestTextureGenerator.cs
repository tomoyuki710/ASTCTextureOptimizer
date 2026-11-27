using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AstcOptimizerDev
{
    /// <summary>
    /// Phase 1 用の人工テスト画像を生成する（仕様第12章）。乱数は決定的なハッシュで生成し、再実行で同じ画像になる。
    /// 既存ファイルは上書きしない（不要な差分を出さないため）。
    /// </summary>
    public static class TestTextureGenerator
    {
        public const string OutputFolder = "Assets/AstcOptimizerDev/TestTextures";

        private delegate Color32 PixelFunction(int x, int y, int width, int height);

        private sealed class TextureSpec
        {
            public string Name;
            public int Width;
            public int Height;
            public PixelFunction Pixel;
            public Action<TextureImporter> Configure;
        }

        [MenuItem("Tools/ASTC Texture Optimizer/Dev/Generate Test Textures")]
        private static void InspectorGenerate()
        {
            List<string> created = GenerateAll();
            Debug.Log($"[{nameof(TestTextureGenerator)}] 生成: {created.Count} 件\n{string.Join("\n", created)}");
        }

        public static List<string> GenerateAll()
        {
            List<string> created = new List<string>();
            foreach (TextureSpec spec in CreateSpecs())
            {
                string assetPath = $"{OutputFolder}/{spec.Name}.png";
                if (File.Exists(assetPath))
                {
                    continue;
                }

                WritePng(assetPath, spec);
                AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
                TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(assetPath);
                spec.Configure?.Invoke(importer);
                importer.SaveAndReimport();
                created.Add(assetPath);
            }

            return created;
        }

        public static IEnumerable<string> GetAllAssetPaths()
        {
            foreach (TextureSpec spec in CreateSpecs())
            {
                yield return $"{OutputFolder}/{spec.Name}.png";
            }
        }

        private static List<TextureSpec> CreateSpecs()
        {
            return new List<TextureSpec>
            {
                new TextureSpec { Name = "Color_Main_512", Width = 512, Height = 512, Pixel = MainColorPixel },
                new TextureSpec
                {
                    Name = "Color_NPOT_300x200", Width = 300, Height = 200, Pixel = MainColorPixel,
                    Configure = importer => importer.npotScale = TextureImporterNPOTScale.None,
                },
                new TextureSpec
                {
                    Name = "Color_NoMip_256", Width = 256, Height = 256, Pixel = MainColorPixel,
                    Configure = importer => importer.mipmapEnabled = false,
                },
                new TextureSpec
                {
                    Name = "Color_Override_256", Width = 256, Height = 256, Pixel = MainColorPixel,
                    Configure = ConfigureAndroidOverride,
                },
                new TextureSpec { Name = "Strip_256x16", Width = 256, Height = 16, Pixel = MainColorPixel },
                new TextureSpec { Name = "Solid_64", Width = 64, Height = 64, Pixel = SolidPixel },
                new TextureSpec
                {
                    Name = "Mask_Linear_256", Width = 256, Height = 256, Pixel = MaskPixel,
                    Configure = importer => importer.sRGBTexture = false,
                },
                new TextureSpec
                {
                    Name = "Alpha_256", Width = 256, Height = 256, Pixel = AlphaPixel,
                    Configure = importer => importer.alphaIsTransparency = true,
                },
                new TextureSpec
                {
                    Name = "Normal_256", Width = 256, Height = 256, Pixel = NormalPixel,
                    Configure = importer => importer.textureType = TextureImporterType.NormalMap,
                },

                // 比較ビューのピクセル精度確認用（仕様第9.2節(5)）。
                new TextureSpec { Name = "PixelGrid_2048", Width = 2048, Height = 2048, Pixel = PixelGridPixel },
                new TextureSpec
                {
                    Name = "PixelGrid_4096", Width = 4096, Height = 4096, Pixel = PixelGridPixel,
                    Configure = importer => importer.maxTextureSize = 4096,
                },
                new TextureSpec
                {
                    Name = "PixelGrid_NPOT_300x200_NoMip", Width = 300, Height = 200, Pixel = PixelGridPixel,
                    Configure = importer =>
                    {
                        importer.npotScale = TextureImporterNPOTScale.None;
                        importer.mipmapEnabled = false;
                    },
                },
            };
        }

        /// <summary>
        /// 1px チェッカー + 64px ごとの青い格子線 + 中央の単一ピクセル線（縦: 赤、横: 緑）+ 隅の向きマーカー
        /// （左下: 赤、右上: 緑、左上: 青。Unity の座標は下から上）。
        /// </summary>
        private static Color32 PixelGridPixel(int x, int y, int width, int height)
        {
            const int marker = 16;
            if (x < marker && y < marker)
            {
                return new Color32(255, 0, 0, 255);
            }

            if (x >= width - marker && y >= height - marker)
            {
                return new Color32(0, 255, 0, 255);
            }

            if (x < marker && y >= height - marker)
            {
                return new Color32(0, 0, 255, 255);
            }

            if (x == width / 2)
            {
                return new Color32(255, 0, 0, 255);
            }

            if (y == height / 2)
            {
                return new Color32(0, 255, 0, 255);
            }

            if (x % 64 == 0 || y % 64 == 0)
            {
                return new Color32(0, 0, 255, 255);
            }

            return ((x + y) & 1) == 0 ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 255);
        }

        private static void ConfigureAndroidOverride(TextureImporter importer)
        {
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings("Android");
            android.overridden = true;
            android.format = TextureImporterFormat.ASTC_4x4;
            android.compressionQuality = 50;
            importer.SetPlatformTextureSettings(android);
        }

        private static void WritePng(string assetPath, TextureSpec spec)
        {
            Texture2D texture = new Texture2D(spec.Width, spec.Height, TextureFormat.RGBA32, false, true);
            try
            {
                Color32[] pixels = new Color32[spec.Width * spec.Height];
                for (int y = 0; y < spec.Height; y++)
                {
                    for (int x = 0; x < spec.Width; x++)
                    {
                        pixels[(y * spec.Width) + x] = spec.Pixel(x, y, spec.Width, spec.Height);
                    }
                }

                texture.SetPixels32(pixels);
                texture.Apply(false);
                Directory.CreateDirectory(Path.GetDirectoryName(assetPath));
                File.WriteAllBytes(assetPath, texture.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        /// <summary>
        /// 象限ごとに異なる内容: 左下=グラデーション、右下=ノイズ、左上=細線と文字風パターン、右上=チェッカーと原色。
        /// 向き確認用に左下隅を赤、右下隅を緑、左上隅を青のマーカーにする（Unity の座標は下から上）。
        /// </summary>
        private static Color32 MainColorPixel(int x, int y, int width, int height)
        {
            int marker = Math.Max(2, Math.Min(width, height) / 32);
            if (x < marker && y < marker)
            {
                return new Color32(255, 0, 0, 255);
            }

            if (x >= width - marker && y < marker)
            {
                return new Color32(0, 255, 0, 255);
            }

            if (x < marker && y >= height - marker)
            {
                return new Color32(0, 0, 255, 255);
            }

            bool isRight = x >= width / 2;
            bool isTop = y >= height / 2;
            float u = (float)x / Math.Max(1, width - 1);
            float v = (float)y / Math.Max(1, height - 1);

            if (!isRight && !isTop)
            {
                return new Color32(ToByte(u * 2f), ToByte(v * 2f), ToByte(1f - (u * v * 4f)), 255);
            }

            if (isRight && !isTop)
            {
                float n = Hash01(x, y, 1);
                float smooth = ValueNoise(x / 8f, y / 8f, 2);
                return new Color32(ToByte((n * 0.3f) + (smooth * 0.7f)), ToByte(smooth), ToByte(n), 255);
            }

            if (!isRight)
            {
                bool isLine = x % 7 == 0 || (x + y) % 11 == 0;
                bool isGlyph = ((x / 2) % 5 < 3) && ((y / 3) % 4 == 1) && Hash01(x / 6, y / 12, 3) > 0.4f;
                byte value = isLine || isGlyph ? (byte)20 : (byte)235;
                return new Color32(value, value, value, 255);
            }

            bool isChecker = ((x + y) & 1) == 0;
            int band = (y * 6 / Math.Max(1, height)) % 3;
            if (x % 32 < 16)
            {
                return isChecker ? new Color32(255, 255, 255, 255) : new Color32(0, 0, 0, 255);
            }

            switch (band)
            {
                case 0:
                    return new Color32(255, 0, 0, 255);
                case 1:
                    return new Color32(0, 255, 0, 255);
                default:
                    return new Color32(0, 0, 255, 255);
            }
        }

        private static Color32 SolidPixel(int x, int y, int width, int height)
        {
            return new Color32(180, 90, 40, 255);
        }

        /// <summary>R=二値 Metallic、G=AO グラデーション、B=ノイズ、A=Smoothness。</summary>
        private static Color32 MaskPixel(int x, int y, int width, int height)
        {
            bool isMetal = ValueNoise(x / 16f, y / 16f, 4) > 0.5f;
            float ao = (float)y / Math.Max(1, height - 1);
            float noise = Hash01(x, y, 5);
            float smoothness = ValueNoise(x / 32f, y / 32f, 6);
            return new Color32(isMetal ? (byte)255 : (byte)0, ToByte(ao), ToByte(noise), ToByte(smoothness));
        }

        /// <summary>カットアウト（円）+ 半透明グラデーション。</summary>
        private static Color32 AlphaPixel(int x, int y, int width, int height)
        {
            Color32 color = MainColorPixel(x, y, width, height);
            float dx = (x - (width * 0.5f)) / width;
            float dy = (y - (height * 0.5f)) / height;
            float distance = (float)Math.Sqrt((dx * dx) + (dy * dy));
            if (y >= height / 2)
            {
                color.a = distance < 0.3f ? (byte)255 : (byte)0;
            }
            else
            {
                color.a = ToByte((float)x / Math.Max(1, width - 1));
            }

            return color;
        }

        /// <summary>既知の法線: 半球のバンプを格子状に配置し、接空間法線を RGB にエンコード。</summary>
        private static Color32 NormalPixel(int x, int y, int width, int height)
        {
            const int cell = 32;
            float cx = ((x % cell) + 0.5f - (cell * 0.5f)) / (cell * 0.5f);
            float cy = ((y % cell) + 0.5f - (cell * 0.5f)) / (cell * 0.5f);
            float r2 = (cx * cx) + (cy * cy);
            float nx = 0f;
            float ny = 0f;
            float nz = 1f;
            if (r2 < 0.8f)
            {
                nx = cx * 0.8f;
                ny = cy * 0.8f;
                nz = (float)Math.Sqrt(Math.Max(0.0, 1.0 - (nx * nx) - (ny * ny)));
            }

            return new Color32(ToByte((nx * 0.5f) + 0.5f), ToByte((ny * 0.5f) + 0.5f), ToByte((nz * 0.5f) + 0.5f), 255);
        }

        private static float ValueNoise(float x, float y, int seed)
        {
            int x0 = (int)Math.Floor(x);
            int y0 = (int)Math.Floor(y);
            float fx = x - x0;
            float fy = y - y0;
            float sx = fx * fx * (3f - (2f * fx));
            float sy = fy * fy * (3f - (2f * fy));
            float a = Hash01(x0, y0, seed);
            float b = Hash01(x0 + 1, y0, seed);
            float c = Hash01(x0, y0 + 1, seed);
            float d = Hash01(x0 + 1, y0 + 1, seed);
            float top = a + ((b - a) * sx);
            float bottom = c + ((d - c) * sx);
            return top + ((bottom - top) * sy);
        }

        private static float Hash01(int x, int y, int seed)
        {
            unchecked
            {
                uint h = (uint)((x * 374761393) + (y * 668265263) + (seed * 1442695041));
                h = (h ^ (h >> 13)) * 1274126177u;
                h ^= h >> 16;
                return (h & 0xFFFFFF) / 16777215f;
            }
        }

        private static byte ToByte(float value)
        {
            float clamped = Math.Max(0f, Math.Min(1f, value));
            return (byte)Math.Round(clamped * 255f);
        }
    }
}
