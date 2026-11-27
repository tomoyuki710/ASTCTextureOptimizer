using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;

namespace AstcOptimizerDev.Tests
{
    public class CachedCandidateEvaluatorTests
    {
        private const string Guid = "0123456789abcdef0123456789abcdef";
        private const string Fingerprint = "fp-1";
        private const int Size = 256;

        private static readonly CompressionCandidate Candidate8x8 = new CompressionCandidate(AstcBlockFormat.Astc8x8, CompressorQuality.Normal);

        private string _rootDirectory;
        private LocalCacheStore _store;

        /// <summary>評価回数を数える評価器。結果は factory で作る。</summary>
        private sealed class CountingEvaluator : ICandidateEvaluator
        {
            private readonly Func<CompressionCandidate, CandidateMetrics> _factory;

            public CountingEvaluator(Func<CompressionCandidate, CandidateMetrics> factory)
            {
                _factory = factory;
            }

            public int Count { get; private set; }

            public CandidateMetrics Evaluate(CompressionCandidate candidate, long payloadBytes, CancellationToken cancellationToken)
            {
                Count++;
                CandidateMetrics metrics = _factory(candidate);
                metrics.Candidate = candidate;
                metrics.PayloadBytes = payloadBytes;
                return metrics;
            }
        }

        [SetUp]
        public void SetUp()
        {
            _rootDirectory = Path.Combine(Path.GetTempPath(), "AstcCachedEvaluatorTests_" + System.Guid.NewGuid().ToString("N"));
            _store = new LocalCacheStore(_rootDirectory);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_rootDirectory))
            {
                Directory.Delete(_rootDirectory, true);
            }
        }

        [Test]
        public void Miss_EvaluatesAndSaves_ThenHitAfterReload()
        {
            CountingEvaluator inner = new CountingEvaluator(_ => ColorMetrics(0.4));
            CachedCandidateEvaluator first = CreateEvaluator(LoadOrCreate(), TextureUsage.Color, null, () => inner);
            CandidateMetrics evaluated = first.Evaluate(Candidate8x8, 4096, CancellationToken.None);

            Assert.AreEqual(1, inner.Count);
            Assert.AreEqual(1, first.EvaluatedCount);
            Assert.IsTrue(File.Exists(_store.GetFilePath(Guid)), "評価した候補はすぐ保存すること。");

            int factoryCalls = 0;
            CachedCandidateEvaluator second = CreateEvaluator(LoadOrCreate(), TextureUsage.Color, null, () =>
            {
                factoryCalls++;
                return inner;
            });
            CandidateMetrics cached = second.Evaluate(Candidate8x8, 4096, CancellationToken.None);

            Assert.AreEqual(0, factoryCalls, "保存済みなら内側の評価器を作らない。");
            Assert.IsFalse(second.HasCreatedInner);
            Assert.AreEqual(1, second.CacheHitCount);
            Assert.AreEqual(Candidate8x8, cached.Candidate);
            Assert.AreEqual(evaluated.ColorMips[0].MeanDeltaE, cached.ColorMips[0].MeanDeltaE);
            Assert.AreEqual(evaluated.ColorMips[0].Ssim, cached.ColorMips[0].Ssim);
        }

        [Test]
        public void DifferentPayload_IsEvaluatedAgain()
        {
            SaveOne(TextureUsage.Color, ColorMetrics(0.4), 4096);

            CountingEvaluator inner = new CountingEvaluator(_ => ColorMetrics(0.4));
            CachedCandidateEvaluator evaluator = CreateEvaluator(LoadOrCreate(), TextureUsage.Color, null, () => inner);
            evaluator.Evaluate(Candidate8x8, 8192, CancellationToken.None);

            Assert.AreEqual(1, inner.Count);
        }

        [Test]
        public void DifferentUsage_IsEvaluatedAgain()
        {
            SaveOne(TextureUsage.Color, ColorMetrics(0.4), 4096);

            CountingEvaluator inner = new CountingEvaluator(_ => AlphaMetrics(0.5));
            CachedCandidateEvaluator evaluator = CreateEvaluator(LoadOrCreate(), TextureUsage.ColorWithAlpha, new[] { 0.5 }, () => inner);
            evaluator.Evaluate(Candidate8x8, 4096, CancellationToken.None);

            Assert.AreEqual(1, inner.Count);
        }

        [Test]
        public void AlphaWithMissingCutoff_IsEvaluatedAgain_AndReplaced()
        {
            SaveOne(TextureUsage.ColorWithAlpha, AlphaMetrics(0.5), 4096);

            CountingEvaluator inner = new CountingEvaluator(_ => AlphaMetrics(0.5, 0.3));
            CachedCandidateEvaluator needs03 = CreateEvaluator(LoadOrCreate(), TextureUsage.ColorWithAlpha, new[] { 0.3 }, () => inner);
            needs03.Evaluate(Candidate8x8, 4096, CancellationToken.None);
            Assert.AreEqual(1, inner.Count, "必要な cutoff が無ければ評価し直す。");

            CachedCandidateEvaluator again = CreateEvaluator(LoadOrCreate(), TextureUsage.ColorWithAlpha, new[] { 0.3, 0.5 }, () => inner);
            again.Evaluate(Candidate8x8, 4096, CancellationToken.None);
            Assert.AreEqual(1, inner.Count, "評価し直した測定値で置き換わり、次は保存済みを使う。");
            Assert.AreEqual(1, LoadOrCreate().sources[0].candidates.Count);
        }

        [Test]
        public void FailedCandidate_IsNotSaved()
        {
            CountingEvaluator inner = new CountingEvaluator(c => CandidateMetrics.CreateFailed(c, 0, TextureUsage.Color, "失敗"));
            CachedCandidateEvaluator evaluator = CreateEvaluator(LoadOrCreate(), TextureUsage.Color, null, () => inner);
            CandidateMetrics metrics = evaluator.Evaluate(Candidate8x8, 4096, CancellationToken.None);

            Assert.AreEqual(CandidateEvaluationStatus.Failed, metrics.Status);
            Assert.IsFalse(File.Exists(_store.GetFilePath(Guid)));
        }

        [Test]
        public void InnerIsCreatedOnlyOnce()
        {
            int factoryCalls = 0;
            CountingEvaluator inner = new CountingEvaluator(_ => ColorMetrics(0.4));
            CachedCandidateEvaluator evaluator = CreateEvaluator(LoadOrCreate(), TextureUsage.Color, null, () =>
            {
                factoryCalls++;
                return inner;
            });

            evaluator.Evaluate(Candidate8x8, 4096, CancellationToken.None);
            evaluator.Evaluate(new CompressionCandidate(AstcBlockFormat.Astc10x10, CompressorQuality.Normal), 2704, CancellationToken.None);

            Assert.AreEqual(1, factoryCalls);
            Assert.AreEqual(2, inner.Count);
        }

        [Test]
        public void SearchTwice_SecondRunEvaluatesNothing_AndKeepsOutcomes()
        {
            // 8x8 までは合格（平均 ΔE 0.4）、それより小さい形式は不合格（3.0）。
            Func<CompressionCandidate, CandidateMetrics> factory = c => ColorMetrics(c.Format.BlockWidth <= 8 ? 0.4 : 3.0);

            CountingEvaluator firstInner = new CountingEvaluator(factory);
            OptimizationResult first = RunSearch(CreateEvaluator(LoadOrCreate(), TextureUsage.Color, null, () => firstInner));
            Assert.Greater(firstInner.Count, 0);

            CountingEvaluator secondInner = new CountingEvaluator(factory);
            CachedCandidateEvaluator cached = CreateEvaluator(LoadOrCreate(), TextureUsage.Color, null, () => secondInner);
            OptimizationResult second = RunSearch(cached);

            Assert.AreEqual(0, secondInner.Count, "2 回目は圧縮・評価を行わない。");
            Assert.IsFalse(cached.HasCreatedInner);
            Assert.AreEqual(firstInner.Count, cached.CacheHitCount);
            Assert.AreEqual(first.Status, second.Status);
            Assert.AreEqual(first.Recommended, second.Recommended);
            CollectionAssert.AreEqual(first.Candidates.Select(r => r.Outcome).ToList(), second.Candidates.Select(r => r.Outcome).ToList());
        }

        private OptimizationResult RunSearch(ICandidateEvaluator evaluator)
        {
            OptimizationResult result = new OptimizationResult
            {
                Width = Size,
                Height = Size,
                MipCount = 1,
                CurrentBytes = AstcMemoryEstimator.CalculateTotalBytes(Size, Size, 1, AstcBlockFormat.Astc4x4),
                BaselineMetrics = ColorMetrics(0.2),
            };
            CandidateSearch.Search(result, evaluator, new ColorQualityPolicy(), QualityProfile.CreateStrict(), new SearchSettings(), CancellationToken.None);
            return result;
        }

        private void SaveOne(TextureUsage usage, CandidateMetrics metrics, long payloadBytes)
        {
            CountingEvaluator inner = new CountingEvaluator(_ => metrics);
            IReadOnlyList<double> cutoffs = usage == TextureUsage.ColorWithAlpha ? new[] { 0.5 } : null;
            CreateEvaluator(LoadOrCreate(), usage, cutoffs, () => inner).Evaluate(Candidate8x8, payloadBytes, CancellationToken.None);
        }

        private CachedCandidateEvaluator CreateEvaluator(CacheFile file, TextureUsage usage, IReadOnlyList<double> cutoffs, Func<ICandidateEvaluator> createInner)
        {
            CacheSource source = CacheEntries.GetOrAddSource(file, Fingerprint);
            return new CachedCandidateEvaluator(_store, file, source, usage, cutoffs, createInner);
        }

        private CacheFile LoadOrCreate()
        {
            return _store.TryLoad(Guid, out CacheFile file, out _) ? file : CacheEntries.CreateFile(Guid);
        }

        private static CandidateMetrics ColorMetrics(double mean)
        {
            return QualityPolicyTests.Color(QualityPolicyTests.Mip(0, Size, mean, 2.0, 0.999, 0.99));
        }

        private static CandidateMetrics AlphaMetrics(params double[] cutoffs)
        {
            MipAlphaMetrics mip = new MipAlphaMetrics { MipLevel = 0, Width = Size, Height = Size, AlphaMae = 0.01 };
            mip.Cutoffs.AddRange(cutoffs.Select(c => new CutoffMetrics { Cutoff = c, MismatchRate = 0.001 }));
            CandidateMetrics metrics = new CandidateMetrics { Status = CandidateEvaluationStatus.Evaluated, Usage = TextureUsage.ColorWithAlpha };
            metrics.AlphaMips.Add(mip);
            return metrics;
        }
    }
}
