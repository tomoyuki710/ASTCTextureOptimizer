using System;
using System.Collections.Generic;
using System.IO;
using AstcTextureOptimizer.Editor;
using UnityEngine;

namespace AstcOptimizerDev
{
    /// <summary>
    /// 目視確認用の簡易比較画像（Phase 3 の原寸比較ビューの代用ではない）。
    /// 参照・現行・候補の mip 0 から同じ領域を切り出し、最近傍で拡大して横に並べた PNG を書き出す。
    /// アルファ付きは中間灰の背景に合成して表示する。一時評価アセットだけを再インポートする。
    /// </summary>
    public static class ComparisonImageExporter
    {
        private const int CropSize = 96;
        private const int Zoom = 4;
        private const int Gap = 4;
        private const byte DisplayBackground = 128;

        public static void Export(string guid, CompressionCandidate candidate, int centerX, int centerY, bool hasAlpha, string outputPath)
        {
            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(guid);
            List<DecodedMip> images = new List<DecodedMip>();
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot);
                images.Add(TextureDecodeBackend.ReadUncompressedMip(((Texture2D)backend.ImportReference().Texture), 0));
                images.Add(TextureDecodeBackend.DecodeMipViaGpu(((Texture2D)backend.ImportCurrent().Texture), 0));
                images.Add(TextureDecodeBackend.DecodeMipViaGpu(((Texture2D)backend.ImportCandidate(candidate).Texture), 0));
            }

            int width = images[0].Width;
            int height = images[0].Height;
            int crop = Math.Min(CropSize, Math.Min(width, height));
            int left = Clamp(centerX - (crop / 2), 0, width - crop);
            int bottom = Clamp(centerY - (crop / 2), 0, height - crop);

            int cell = crop * Zoom;
            int outputWidth = (cell * images.Count) + (Gap * (images.Count - 1));
            byte[] output = new byte[outputWidth * cell * 4];
            for (int i = 0; i < output.Length; i++)
            {
                output[i] = 255;
            }

            for (int n = 0; n < images.Count; n++)
            {
                int offsetX = n * (cell + Gap);
                CopyZoomed(images[n], left, bottom, crop, hasAlpha, output, outputWidth, offsetX);
            }

            Texture2D texture = new Texture2D(outputWidth, cell, TextureFormat.RGBA32, false, true);
            try
            {
                texture.SetPixelData(output, 0);
                texture.Apply(false);
                Directory.CreateDirectory(Path.GetDirectoryName(outputPath));
                File.WriteAllBytes(outputPath, texture.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }

        private static void CopyZoomed(DecodedMip source, int left, int bottom, int crop, bool hasAlpha, byte[] output, int outputWidth, int offsetX)
        {
            double background = ColorSpaceConversion.SrgbByteToLinear(DisplayBackground);
            for (int y = 0; y < crop * Zoom; y++)
            {
                for (int x = 0; x < crop * Zoom; x++)
                {
                    int sourceIndex = (((bottom + (y / Zoom)) * source.Width) + left + (x / Zoom)) * 4;
                    int targetIndex = ((y * outputWidth) + offsetX + x) * 4;
                    for (int c = 0; c < 3; c++)
                    {
                        byte value = source.Rgba32[sourceIndex + c];
                        if (hasAlpha)
                        {
                            double alpha = source.Rgba32[sourceIndex + 3] / 255.0;
                            double linear = (ColorSpaceConversion.SrgbByteToLinear(value) * alpha) + (background * (1.0 - alpha));
                            value = (byte)Math.Round(Math.Max(0, Math.Min(1, ColorSpaceConversion.LinearToSrgb(linear))) * 255.0);
                        }

                        output[targetIndex + c] = value;
                    }

                    output[targetIndex + 3] = 255;
                }
            }
        }

        private static int Clamp(int value, int minimum, int maximum)
        {
            return Math.Max(minimum, Math.Min(maximum, value));
        }
    }
}
