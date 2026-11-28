using System;
using System.Linq;
using System.Threading;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;

namespace AstcOptimizerDev.Tests
{
    /// <summary>再判定で測定値の無い候補（Missing）を未評価として扱い、合格にしないことの確認。</summary>
    public class RejudgeSearchTests
    {
        private const int Size = 256;

        private sealed class FuncEvaluator : ICandidateEvaluator
        {
            private readonly Func<CompressionCandidate, long, CandidateMetrics> _factory;

            public FuncEvaluator(Func<CompressionCandidate, long, CandidateMetrics> factory)
            {
                _factory = factory;
            }

            public CandidateMetrics Evaluate(CompressionCandidate candidate, long payloadBytes, CancellationToken cancellationToken)
            {
                CandidateMetrics metrics = _factory(candidate, payloadBytes);
                metrics.Candidate = candidate;
                metrics.PayloadBytes = payloadBytes;
                return metrics;
            }
        }

        [Test]
        public void AllMissing_IsNotAnalyzed_AndNothingPasses()
        {
            OptimizationResult result = Run((c, bytes) => Missing(c, bytes));

            Assert.AreEqual(OptimizationStatus.NotAnalyzed, result.Status);
            Assert.IsNull(result.Recommended);
            Assert.IsFalse(result.Candidates.Any(record => record.Outcome == CandidateOutcome.Passed));
            Assert.IsTrue(result.Candidates.Any(record => record.Outcome == CandidateOutcome.NotEvaluated));
        }

        [Test]
        public void SmallerMissing_LargerPassing_RecommendsWithWarning()
        {
            // 10x10 以上（より小さい容量）は未保存、8x8 以下は合格。
            OptimizationResult result = Run((c, bytes) => c.Format.BlockWidth >= 10 ? Missing(c, bytes) : Color(0.4));

            Assert.AreEqual(OptimizationStatus.Recommend, result.Status);
            Assert.AreEqual(AstcBlockFormat.Astc8x8, result.Recommended.Value.Format);
            Assert.IsTrue(result.Warnings.Any(warning => warning.ToString().Contains("未評価")));
        }

        [Test]
        public void OthersRejected_WithSomeMissing_IsNotKeepCurrent()
        {
            // 12x12 だけ未保存、それ以外は不合格（平均 ΔE 3.0）。未保存の候補が合格する可能性があるので現行維持にしない。
            OptimizationResult result = Run((c, bytes) => c.Format.BlockWidth == 12 ? Missing(c, bytes) : Color(3.0));

            Assert.AreEqual(OptimizationStatus.NotAnalyzed, result.Status);
            Assert.IsNull(result.Recommended);
        }

        [Test]
        public void NoMissing_AllRejected_IsStillKeepCurrent()
        {
            OptimizationResult result = Run((c, bytes) => Color(3.0));

            Assert.AreEqual(OptimizationStatus.KeepCurrent, result.Status);
        }

        private static OptimizationResult Run(Func<CompressionCandidate, long, CandidateMetrics> factory)
        {
            OptimizationResult result = new OptimizationResult
            {
                Width = Size,
                Height = Size,
                MipCount = 1,
                CurrentBytes = AstcMemoryEstimator.CalculateTotalBytes(Size, Size, 1, AstcBlockFormat.Astc4x4),
                BaselineMetrics = Color(0.2),
            };
            CandidateSearch.Search(result, new FuncEvaluator(factory), new ColorQualityPolicy(), new QualityProfile(), new SearchSettings(), CancellationToken.None);
            return result;
        }

        private static CandidateMetrics Missing(CompressionCandidate candidate, long bytes)
        {
            return CandidateMetrics.CreateMissing(candidate, bytes, TextureUsage.Color, "測定値が保存されていない");
        }

        private static CandidateMetrics Color(double mean)
        {
            return QualityPolicyTests.Color(QualityPolicyTests.Mip(0, Size, mean, 2.0, 0.999, 0.99));
        }
    }
}
