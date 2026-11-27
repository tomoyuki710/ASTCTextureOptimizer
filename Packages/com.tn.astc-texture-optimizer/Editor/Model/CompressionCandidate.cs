using System;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// Compressor Quality。値は TextureImporterPlatformSettings.compressionQuality に渡す値（仕様第3章）。
    /// </summary>
    public enum CompressorQuality
    {
        Fast = 0,
        Normal = 50,
        Best = 100,
    }

    /// <summary>
    /// 評価候補 = ASTC ブロックサイズ + Compressor Quality。
    /// </summary>
    public readonly struct CompressionCandidate : IEquatable<CompressionCandidate>
    {
        public CompressionCandidate(AstcBlockFormat format, CompressorQuality quality)
        {
            Format = format;
            Quality = quality;
        }

        public AstcBlockFormat Format { get; }

        public CompressorQuality Quality { get; }

        public string Name => $"{Format.Name}/{Quality}";

        public bool Equals(CompressionCandidate other)
        {
            return Format.Equals(other.Format) && Quality == other.Quality;
        }

        public override bool Equals(object obj)
        {
            return obj is CompressionCandidate other && Equals(other);
        }

        public override int GetHashCode()
        {
            return (Format.GetHashCode() * 397) ^ (int)Quality;
        }

        public override string ToString()
        {
            return Name;
        }
    }
}
