using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;

namespace AstcOptimizerDev.Tests
{
    public class CandidateSearchTests
    {
        private const int Size = 256;

        private static readonly QualityProfile Profile = new QualityProfile();

        /// <summary>候補ごとに平均 ΔE を返すモック。未登録の候補は不合格（平均 ΔE 3.0）。</summary>
        private sealed class MockEvaluator : ICandidateEvaluator
        {
            private readonly Dictionary<CompressionCandidate, Func<CandidateMetrics>> _results = new Dictionary<CompressionCandidate, Func<CandidateMetrics>>();

            public List<CompressionCandidate> Evaluated { get; } = new List<CompressionCandidate>();

            public Action AfterEvaluate { get; set; }

            public MockEvaluator WithMean(AstcBlockFormat format, CompressorQuality quality, double mean)
            {
                _results[new CompressionCandidate(format, quality)] = () => Metrics(mean);
                return this;
            }

            public MockEvaluator With(AstcBlockFormat format, CompressorQuality quality, Func<CandidateMetrics> factory)
            {
                _results[new CompressionCandidate(format, quality)] = factory;
                return this;
            }

            public CandidateMetrics Evaluate(CompressionCandidate candidate, long payloadBytes, CancellationToken cancellationToken)
            {
                Evaluated.Add(candidate);
                CandidateMetrics metrics = _results.TryGetValue(candidate, out Func<CandidateMetrics> factory) ? factory() : Metrics(3.0);
                metrics.Candidate = candidate;
                metrics.PayloadBytes = payloadBytes;
                AfterEvaluate?.Invoke();
                return metrics;
            }
        }

        private static CandidateMetrics Metrics(double mean)
        {
            // p99 は固定し、合否は平均 ΔE（絶対閾値 1.0）で決まるようにする。
            return QualityPolicyTests.Color(QualityPolicyTests.Mip(0, Size, mean, 2.0, 0.999, 0.99));
        }

        private static OptimizationResult CreateResult(AstcBlockFormat current, double baselineMean = 0.2)
        {
            return new OptimizationResult
            {
                Width = Size,
                Height = Size,
                MipCount = 1,
                CurrentBytes = AstcMemoryEstimator.CalculateTotalBytes(Size, Size, 1, current),
                BaselineMetrics = Metrics(baselineMean),
            };
        }

        private static OptimizationResult Run(MockEvaluator evaluator, OptimizationResult result, SearchSettings settings = null, CancellationToken token = default)
        {
            CandidateSearch.Search(result, evaluator, new ColorQualityPolicy(), Profile, settings ?? new SearchSettings(), token);
            return result;
        }

        private static CandidateOutcome OutcomeOf(OptimizationResult result, AstcBlockFormat format, CompressorQuality quality)
        {
            return result.Candidates.Single(record => record.Candidate.Equals(new CompressionCandidate(format, quality))).Outcome;
        }

        [Test]
        public void SelectsSmallestPassingPayload()
        {
            MockEvaluator evaluator = new MockEvaluator()
                .WithMean(AstcBlockFormat.Astc12x12, CompressorQuality.Best, 3.0)
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Best, 0.5)
                .WithMean(AstcBlockFormat.Astc8x8, CompressorQuality.Best, 0.3);
            OptimizationResult result = Run(evaluator, CreateResult(AstcBlockFormat.Astc6x6));

            Assert.AreEqual(OptimizationStatus.Recommend, result.Status);
            Assert.AreEqual(new CompressionCandidate(AstcBlockFormat.Astc10x10, CompressorQuality.Best), result.Recommended);
            Assert.AreEqual(CandidateOutcome.Rejected, OutcomeOf(result, AstcBlockFormat.Astc12x12, CompressorQuality.Best));
            Assert.AreEqual(CandidateOutcome.NotEvaluated, OutcomeOf(result, AstcBlockFormat.Astc8x8, CompressorQuality.Best), "より小さい容量で合格済み");
            Assert.AreEqual(CandidateOutcome.NotEvaluated, OutcomeOf(result, AstcBlockFormat.Astc6x6, CompressorQuality.Best), "現行以上の容量");
            Assert.AreEqual(CandidateOutcome.NotEvaluated, OutcomeOf(result, AstcBlockFormat.Astc4x4, CompressorQuality.Best));
            CollectionAssert.DoesNotContain(evaluator.Evaluated, new CompressionCandidate(AstcBlockFormat.Astc6x6, CompressorQuality.Best));
            Assert.Greater(result.SavedBytes, 0);
        }

        [Test]
        public void NonMonotonicQuality_StillPicksSmallestPassing()
        {
            // 12x12 は合格、10x10 は不合格（画質が単調でないケース）。
            MockEvaluator evaluator = new MockEvaluator()
                .WithMean(AstcBlockFormat.Astc12x12, CompressorQuality.Best, 0.5)
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Best, 3.0);
            OptimizationResult result = Run(evaluator, CreateResult(AstcBlockFormat.Astc6x6));
            Assert.AreEqual(new CompressionCandidate(AstcBlockFormat.Astc12x12, CompressorQuality.Best), result.Recommended);
        }

        [Test]
        public void AllCandidatesFail_KeepCurrent()
        {
            OptimizationResult result = Run(new MockEvaluator(), CreateResult(AstcBlockFormat.Astc6x6));
            Assert.AreEqual(OptimizationStatus.KeepCurrent, result.Status);
            Assert.IsNull(result.Recommended);
            Assert.AreEqual(0, result.SavedBytes);
            Assert.IsTrue(result.Candidates.Where(r => r.Candidate.Format.BlockWidth > 6).All(r => r.Outcome == CandidateOutcome.Rejected));
        }

        [Test]
        public void BaselineBelowAbsoluteThreshold_KeepCurrentWithWarning()
        {
            OptimizationResult result = CreateResult(AstcBlockFormat.Astc6x6);
            result.BaselineMetrics = QualityPolicyTests.Color(QualityPolicyTests.Mip(0, Size, 1.5, 4.0));
            MockEvaluator evaluator = new MockEvaluator();
            Run(evaluator, result);
            Assert.AreEqual(OptimizationStatus.KeepCurrent, result.Status);
            Assert.IsNotEmpty(result.Diagnostics, "基準を外れた指標は開発用の詳細に残す");
            Assert.IsEmpty(result.Warnings, "指標名の並んだ詳細は使う人には見せない（理由の文だけで伝える）");
            Assert.IsEmpty(evaluator.Evaluated, "現行が基準未満なら候補を評価しない");
        }

        [Test]
        public void CurrentIsAlreadySmallest_NoEvaluation()
        {
            MockEvaluator evaluator = new MockEvaluator();
            OptimizationResult result = Run(evaluator, CreateResult(AstcBlockFormat.Astc12x12));
            Assert.AreEqual(OptimizationStatus.KeepCurrent, result.Status);
            Assert.IsEmpty(evaluator.Evaluated);
            Assert.IsTrue(result.Candidates.All(r => r.Outcome == CandidateOutcome.NotEvaluated));
        }

        [Test]
        public void Exhaustive_EvaluatesWholeGroupAndPicksHighestQuality()
        {
            MockEvaluator evaluator = new MockEvaluator()
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Fast, 0.4)
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Normal, 0.8)
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Best, 0.6);
            OptimizationResult result = Run(evaluator, CreateResult(AstcBlockFormat.Astc6x6), new SearchSettings { Mode = SearchMode.Exhaustive });

            Assert.AreEqual(new CompressionCandidate(AstcBlockFormat.Astc10x10, CompressorQuality.Fast), result.Recommended, "Best が常に最良とは仮定しない");
            Assert.AreEqual(3, evaluator.Evaluated.Count(c => c.Format.Equals(AstcBlockFormat.Astc10x10)), "同容量グループは全評価");
        }

        [Test]
        public void Exhaustive_TieBreaksByHigherQuality()
        {
            MockEvaluator evaluator = new MockEvaluator()
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Fast, 0.5)
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Normal, 0.5)
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Best, 0.5);
            OptimizationResult result = Run(evaluator, CreateResult(AstcBlockFormat.Astc6x6), new SearchSettings { Mode = SearchMode.Exhaustive });
            Assert.AreEqual(new CompressionCandidate(AstcBlockFormat.Astc10x10, CompressorQuality.Best), result.Recommended);
        }

        [Test]
        public void FastestPassing_StopsAtFirstPassInGroup()
        {
            MockEvaluator evaluator = new MockEvaluator()
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Fast, 0.6)
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Best, 0.3);
            OptimizationResult result = Run(evaluator, CreateResult(AstcBlockFormat.Astc6x6), new SearchSettings { Mode = SearchMode.Exhaustive, FastestPassing = true });

            Assert.AreEqual(new CompressionCandidate(AstcBlockFormat.Astc10x10, CompressorQuality.Fast), result.Recommended);
            Assert.AreEqual(CandidateOutcome.NotEvaluated, OutcomeOf(result, AstcBlockFormat.Astc10x10, CompressorQuality.Best));
            StringAssert.Contains("Fastest Passing", result.Reason);
        }

        [Test]
        public void FailedEvaluation_IsNotTreatedAsPass()
        {
            MockEvaluator evaluator = new MockEvaluator()
                .With(AstcBlockFormat.Astc12x12, CompressorQuality.Best, () => throw new InvalidOperationException("形式不一致"))
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Best, 0.5);
            OptimizationResult result = Run(evaluator, CreateResult(AstcBlockFormat.Astc6x6));
            Assert.AreEqual(CandidateOutcome.Failed, OutcomeOf(result, AstcBlockFormat.Astc12x12, CompressorQuality.Best));
            Assert.AreEqual(new CompressionCandidate(AstcBlockFormat.Astc10x10, CompressorQuality.Best), result.Recommended);
        }

        [Test]
        public void OnlyUndeterminable_ReviewRequired()
        {
            // mip 数が現行と異なる指標 → 判定不能。
            Func<CandidateMetrics> undeterminable = () => QualityPolicyTests.Color();
            MockEvaluator evaluator = new MockEvaluator()
                .With(AstcBlockFormat.Astc12x12, CompressorQuality.Best, undeterminable)
                .With(AstcBlockFormat.Astc10x10, CompressorQuality.Best, undeterminable);
            OptimizationResult result = Run(evaluator, CreateResult(AstcBlockFormat.Astc6x6));
            Assert.AreEqual(OptimizationStatus.ReviewRequired, result.Status);
            Assert.IsNull(result.Recommended);
        }

        [Test]
        public void Compare_EvaluatesAllAndDoesNotRecommend()
        {
            MockEvaluator evaluator = new MockEvaluator()
                .WithMean(AstcBlockFormat.Astc10x10, CompressorQuality.Best, 0.5)
                .WithMean(AstcBlockFormat.Astc8x8, CompressorQuality.Best, 0.3);
            OptimizationResult result = Run(evaluator, CreateResult(AstcBlockFormat.Astc6x6), new SearchSettings { Mode = SearchMode.Best, CompareAll = true });

            Assert.AreEqual(OptimizationStatus.Compared, result.Status);
            Assert.IsNull(result.Recommended, "Compare は推奨しない");
            Assert.AreEqual(new CompressionCandidate(AstcBlockFormat.Astc10x10, CompressorQuality.Best), result.ReferenceRecommendation, "参考: 現行より小さい合格候補の最小");
            Assert.AreEqual(6, evaluator.Evaluated.Count, "早期終了せず、現行以上の容量も含めて全候補を評価");
            Assert.IsTrue(result.Candidates.All(r => r.Outcome != CandidateOutcome.NotEvaluated));
        }

        [Test]
        public void Compare_EvaluatesEvenWhenBaselineBelowThreshold()
        {
            OptimizationResult result = CreateResult(AstcBlockFormat.Astc6x6);
            result.BaselineMetrics = QualityPolicyTests.Color(QualityPolicyTests.Mip(0, Size, 1.5, 4.0));
            MockEvaluator evaluator = new MockEvaluator();
            Run(evaluator, result, new SearchSettings { Mode = SearchMode.Exhaustive, CompareAll = true });

            Assert.AreEqual(OptimizationStatus.Compared, result.Status);
            Assert.AreEqual(18, evaluator.Evaluated.Count);
            Assert.IsNotEmpty(result.Warnings, "現行が基準未満であることを警告に残す");
        }

        [Test]
        public void Cancellation_StopsAndIsNotSuccess()
        {
            using (CancellationTokenSource source = new CancellationTokenSource())
            {
                MockEvaluator evaluator = new MockEvaluator { AfterEvaluate = source.Cancel };
                OptimizationResult result = Run(evaluator, CreateResult(AstcBlockFormat.Astc6x6), null, source.Token);

                Assert.AreEqual(OptimizationStatus.Cancelled, result.Status);
                Assert.IsNull(result.Recommended);
                Assert.AreEqual(1, evaluator.Evaluated.Count, "キャンセル後は新規候補に着手しない");
                Assert.AreEqual(CandidateSearch.GetCandidates(SearchMode.Best).Count, result.Candidates.Count, "全候補の状態が記録される");
            }
        }
    }
}
