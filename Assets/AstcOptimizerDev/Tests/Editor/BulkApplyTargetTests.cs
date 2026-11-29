using System.Collections.Generic;
using System.Linq;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;

namespace AstcOptimizerDev.Tests
{
    /// <summary>「推奨をまとめて適用」の対象の選び方（適用済みの素材は、比較ウィンドウで別の形式を適用したものも含めて除く）。</summary>
    public class BulkApplyTargetTests
    {
        [Test]
        public void AppliedTextures_AreExcluded()
        {
            OptimizationResult recommended = Create("a", OptimizationStatus.Recommend);
            OptimizationResult appliedElsewhere = Create("b", OptimizationStatus.Recommend);
            OptimizationResult improve = Create("c", OptimizationStatus.ImproveQuality);
            OptimizationResult keep = Create("d", OptimizationStatus.KeepCurrent);

            List<OptimizationResult> targets = AstcOptimizerWindow.SelectBulkApplyTargets(
                new[] { recommended, appliedElsewhere, improve, keep }, new[] { "b" });

            CollectionAssert.AreEqual(new[] { "a" }, targets.Select(result => result.Guid).ToArray(),
                "推奨で、まだ適用していないものだけ（適用済み・画質改善・現行維持は除く）");
        }

        private static OptimizationResult Create(string guid, OptimizationStatus status)
        {
            return new OptimizationResult
            {
                Guid = guid,
                Status = status,
                Recommended = new CompressionCandidate(AstcBlockFormat.Astc8x8, CompressorQuality.Best),
            };
        }
    }
}
