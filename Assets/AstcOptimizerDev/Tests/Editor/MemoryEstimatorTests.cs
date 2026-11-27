using AstcTextureOptimizer.Editor;
using NUnit.Framework;

namespace AstcOptimizerDev.Tests
{
    public class MemoryEstimatorTests
    {
        // 仕様第4章の例: 2048x2048、MipMap なし。
        [TestCase(4, 4194304L)]
        [TestCase(6, 1871424L)]
        [TestCase(8, 1048576L)]
        [TestCase(12, 467856L)]
        public void CalculateMipBytes_SpecExamples(int blockSize, long expected)
        {
            Assert.AreEqual(expected, AstcMemoryEstimator.CalculateMipBytes(2048, 2048, blockSize, blockSize));
        }

        [Test]
        public void CalculateMipBytes_PartialBlocksAreRoundedUp()
        {
            // 300x200 / 6x6 = ceil(50) * ceil(33.3) = 50 * 34 ブロック。
            Assert.AreEqual(50L * 34L * 16L, AstcMemoryEstimator.CalculateMipBytes(300, 200, AstcBlockFormat.Astc6x6));

            // 1x1 でも 1 ブロック。
            Assert.AreEqual(16L, AstcMemoryEstimator.CalculateMipBytes(1, 1, AstcBlockFormat.Astc12x12));
        }

        [Test]
        public void CalculateTotalBytes_SumsEachMipExactly()
        {
            // 256x256 の 4x4 フル mip chain（9 レベル）を手計算と比較する。
            long expected = 0;
            int size = 256;
            for (int level = 0; level < 9; level++)
            {
                int s = System.Math.Max(1, size >> level);
                long blocks = (s + 3) / 4;
                expected += blocks * blocks * 16;
            }

            Assert.AreEqual(expected, AstcMemoryEstimator.CalculateTotalBytes(256, 256, 9, AstcBlockFormat.Astc4x4));
        }

        [Test]
        public void CalculateTotalBytes_NonSquareNpotMipChain()
        {
            // 300x200 → 150x100 → 75x50 → 37x25 → 18x12 → 9x6 → 4x3 → 2x1 → 1x1（9 レベル）、ASTC 8x8。
            int[,] dims =
            {
                { 300, 200 }, { 150, 100 }, { 75, 50 }, { 37, 25 }, { 18, 12 }, { 9, 6 }, { 4, 3 }, { 2, 1 }, { 1, 1 },
            };
            long expected = 0;
            for (int i = 0; i < dims.GetLength(0); i++)
            {
                expected += (long)((dims[i, 0] + 7) / 8) * ((dims[i, 1] + 7) / 8) * 16;
            }

            Assert.AreEqual(expected, AstcMemoryEstimator.CalculateTotalBytes(300, 200, 9, AstcBlockFormat.Astc8x8));
        }

        [Test]
        public void CalculateMipBytes_LargeSizeUses64Bit()
        {
            // 65536x65536 / 4x4 = 16384^2 * 16 = 4294967296（int を超える）。
            Assert.AreEqual(4294967296L, AstcMemoryEstimator.CalculateMipBytes(65536, 65536, AstcBlockFormat.Astc4x4));
        }

        [Test]
        public void InvalidArguments_Throw()
        {
            Assert.Throws<System.ArgumentOutOfRangeException>(() => AstcMemoryEstimator.CalculateMipBytes(0, 1, 4, 4));
            Assert.Throws<System.ArgumentOutOfRangeException>(() => AstcMemoryEstimator.CalculateTotalBytes(4, 4, 0, AstcBlockFormat.Astc4x4));
        }
    }
}
