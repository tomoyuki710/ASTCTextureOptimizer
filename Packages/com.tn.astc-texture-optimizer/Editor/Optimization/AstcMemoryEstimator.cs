using System;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// ASTC LDR の GPU テクスチャペイロード（全 mip 常駐時の推定値）を計算する（仕様第4章）。
    /// 4/3 倍の近似は使わず、各 mip の端数ブロックを含めて 64bit 整数で合算する。
    /// </summary>
    public static class AstcMemoryEstimator
    {
        public static int GetMipWidth(int width, int mipLevel)
        {
            ValidateMipLevel(mipLevel);
            return Math.Max(1, width >> mipLevel);
        }

        public static int GetMipHeight(int height, int mipLevel)
        {
            ValidateMipLevel(mipLevel);
            return Math.Max(1, height >> mipLevel);
        }

        /// <summary>1 mip のバイト数 = ceil(w / bw) * ceil(h / bh) * 16。</summary>
        public static long CalculateMipBytes(int width, int height, int blockWidth, int blockHeight)
        {
            if (width <= 0 || height <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(width), "width/height must be positive.");
            }

            if (blockWidth <= 0 || blockHeight <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(blockWidth), "block size must be positive.");
            }

            long blocksX = (width + (long)blockWidth - 1) / blockWidth;
            long blocksY = (height + (long)blockHeight - 1) / blockHeight;
            return blocksX * blocksY * AstcBlockFormat.BytesPerBlock;
        }

        public static long CalculateMipBytes(int width, int height, AstcBlockFormat format)
        {
            return CalculateMipBytes(width, height, format.BlockWidth, format.BlockHeight);
        }

        /// <summary>mip 0 から mipCount-1 までの合計バイト数。</summary>
        public static long CalculateTotalBytes(int width, int height, int mipCount, AstcBlockFormat format)
        {
            if (mipCount <= 0)
            {
                throw new ArgumentOutOfRangeException(nameof(mipCount), "mipCount must be positive.");
            }

            long total = 0;
            for (int level = 0; level < mipCount; level++)
            {
                total += CalculateMipBytes(GetMipWidth(width, level), GetMipHeight(height, level), format);
            }

            return total;
        }

        private static void ValidateMipLevel(int mipLevel)
        {
            if (mipLevel < 0 || mipLevel > 31)
            {
                throw new ArgumentOutOfRangeException(nameof(mipLevel));
            }
        }
    }
}
