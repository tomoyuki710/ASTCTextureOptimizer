using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 扱う ASTC のブロックサイズ（4x4/5x5/6x6/8x8/10x10/12x12）。LDR と HDR の 2 つの系統がある。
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

        public static readonly AstcBlockFormat AstcHdr4x4 = new AstcBlockFormat(4, TextureImporterFormat.ASTC_HDR_4x4, TextureFormat.ASTC_HDR_4x4, true);
        public static readonly AstcBlockFormat AstcHdr5x5 = new AstcBlockFormat(5, TextureImporterFormat.ASTC_HDR_5x5, TextureFormat.ASTC_HDR_5x5, true);
        public static readonly AstcBlockFormat AstcHdr6x6 = new AstcBlockFormat(6, TextureImporterFormat.ASTC_HDR_6x6, TextureFormat.ASTC_HDR_6x6, true);
        public static readonly AstcBlockFormat AstcHdr8x8 = new AstcBlockFormat(8, TextureImporterFormat.ASTC_HDR_8x8, TextureFormat.ASTC_HDR_8x8, true);
        public static readonly AstcBlockFormat AstcHdr10x10 = new AstcBlockFormat(10, TextureImporterFormat.ASTC_HDR_10x10, TextureFormat.ASTC_HDR_10x10, true);
        public static readonly AstcBlockFormat AstcHdr12x12 = new AstcBlockFormat(12, TextureImporterFormat.ASTC_HDR_12x12, TextureFormat.ASTC_HDR_12x12, true);

        private static readonly AstcBlockFormat[] AllFormats =
        {
            Astc4x4, Astc5x5, Astc6x6, Astc8x8, Astc10x10, Astc12x12,
        };

        private static readonly AstcBlockFormat[] AllHdrFormats =
        {
            AstcHdr4x4, AstcHdr5x5, AstcHdr6x6, AstcHdr8x8, AstcHdr10x10, AstcHdr12x12,
        };

        private AstcBlockFormat(int blockSize, TextureImporterFormat importerFormat, TextureFormat textureFormat, bool isHdr = false)
        {
            BlockWidth = blockSize;
            BlockHeight = blockSize;
            ImporterFormat = importerFormat;
            TextureFormat = textureFormat;
            IsHdr = isHdr;
        }

        /// <summary>ASTC の LDR の 6 形式。4x4 から 12x12 の昇順（ペイロードの降順）。</summary>
        public static IReadOnlyList<AstcBlockFormat> All => AllFormats;

        /// <summary>ASTC HDR の 6 形式。4x4 から 12x12 の昇順。</summary>
        public static IReadOnlyList<AstcBlockFormat> AllHdr => AllHdrFormats;

        public int BlockWidth { get; }

        public int BlockHeight { get; }

        public TextureImporterFormat ImporterFormat { get; }

        public TextureFormat TextureFormat { get; }

        /// <summary>ASTC HDR の形式か。</summary>
        public bool IsHdr { get; }

        /// <summary>TextureImporterFormat の名前と同じ（ASTC_6x6、ASTC_HDR_6x6）。キャッシュと適用の記録の鍵になる。</summary>
        public string Name => IsHdr ? $"ASTC_HDR_{BlockWidth}x{BlockHeight}" : $"ASTC_{BlockWidth}x{BlockHeight}";

        /// <summary>同じ系統（LDR か HDR）の 6 形式。候補は、今の形式と同じ系統の中だけで探す。</summary>
        public static IReadOnlyList<AstcBlockFormat> GetFamily(bool isHdr)
        {
            return isHdr ? AllHdrFormats : AllFormats;
        }

        /// <summary>名前（<see cref="Name"/>）から形式を探す。LDR と HDR の両方から探す。</summary>
        public static bool TryFromName(string name, out AstcBlockFormat format)
        {
            foreach (AstcBlockFormat[] family in new[] { AllFormats, AllHdrFormats })
            {
                foreach (AstcBlockFormat candidate in family)
                {
                    if (candidate.Name == name)
                    {
                        format = candidate;
                        return true;
                    }
                }
            }

            format = default;
            return false;
        }

        public static bool TryFromImporterFormat(TextureImporterFormat importerFormat, out AstcBlockFormat format)
        {
            foreach (AstcBlockFormat[] family in new[] { AllFormats, AllHdrFormats })
            {
                foreach (AstcBlockFormat candidate in family)
                {
                    if (candidate.ImporterFormat == importerFormat)
                    {
                        format = candidate;
                        return true;
                    }
                }
            }

            format = default;
            return false;
        }

        public static bool TryFromTextureFormat(TextureFormat textureFormat, out AstcBlockFormat format)
        {
            foreach (AstcBlockFormat[] family in new[] { AllFormats, AllHdrFormats })
            {
                foreach (AstcBlockFormat candidate in family)
                {
                    if (candidate.TextureFormat == textureFormat)
                    {
                        format = candidate;
                        return true;
                    }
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
