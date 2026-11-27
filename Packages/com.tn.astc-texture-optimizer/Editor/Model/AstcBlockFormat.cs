using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// v1 で扱う ASTC LDR のブロックサイズ（4x4/5x5/6x6/8x8/10x10/12x12）。
    /// TextureImporterFormat と TextureFormat の対応を一箇所にまとめる。
    /// </summary>
    public readonly struct AstcBlockFormat : IEquatable<AstcBlockFormat>
    {
        public const int BytesPerBlock = 16;

        public static readonly AstcBlockFormat Astc4x4 = new AstcBlockFormat(4, TextureImporterFormat.ASTC_4x4, TextureFormat.ASTC_4x4);
        public static readonly AstcBlockFormat Astc5x5 = new AstcBlockFormat(5, TextureImporterFormat.ASTC_5x5, TextureFormat.ASTC_5x5);
        public static readonly AstcBlockFormat Astc6x6 = new AstcBlockFormat(6, TextureImporterFormat.ASTC_6x6, TextureFormat.ASTC_6x6);
        public static readonly AstcBlockFormat Astc8x8 = new AstcBlockFormat(8, TextureImporterFormat.ASTC_8x8, TextureFormat.ASTC_8x8);
        public static readonly AstcBlockFormat Astc10x10 = new AstcBlockFormat(10, TextureImporterFormat.ASTC_10x10, TextureFormat.ASTC_10x10);
        public static readonly AstcBlockFormat Astc12x12 = new AstcBlockFormat(12, TextureImporterFormat.ASTC_12x12, TextureFormat.ASTC_12x12);

        private static readonly AstcBlockFormat[] AllFormats =
        {
            Astc4x4, Astc5x5, Astc6x6, Astc8x8, Astc10x10, Astc12x12,
        };

        private AstcBlockFormat(int blockSize, TextureImporterFormat importerFormat, TextureFormat textureFormat)
        {
            BlockWidth = blockSize;
            BlockHeight = blockSize;
            ImporterFormat = importerFormat;
            TextureFormat = textureFormat;
        }

        /// <summary>4x4 から 12x12 の昇順（ペイロードの降順）。</summary>
        public static IReadOnlyList<AstcBlockFormat> All => AllFormats;

        public int BlockWidth { get; }

        public int BlockHeight { get; }

        public TextureImporterFormat ImporterFormat { get; }

        public TextureFormat TextureFormat { get; }

        public string Name => $"ASTC_{BlockWidth}x{BlockHeight}";

        public static bool TryFromImporterFormat(TextureImporterFormat importerFormat, out AstcBlockFormat format)
        {
            foreach (AstcBlockFormat candidate in AllFormats)
            {
                if (candidate.ImporterFormat == importerFormat)
                {
                    format = candidate;
                    return true;
                }
            }

            format = default;
            return false;
        }

        public static bool TryFromTextureFormat(TextureFormat textureFormat, out AstcBlockFormat format)
        {
            foreach (AstcBlockFormat candidate in AllFormats)
            {
                if (candidate.TextureFormat == textureFormat)
                {
                    format = candidate;
                    return true;
                }
            }

            format = default;
            return false;
        }

        public bool Equals(AstcBlockFormat other)
        {
            return ImporterFormat == other.ImporterFormat;
        }

        public override bool Equals(object obj)
        {
            return obj is AstcBlockFormat other && Equals(other);
        }

        public override int GetHashCode()
        {
            return (int)ImporterFormat;
        }

        public override string ToString()
        {
            return Name;
        }
    }
}
