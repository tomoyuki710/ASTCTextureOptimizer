using AstcTextureOptimizer.Editor;
using NUnit.Framework;

namespace AstcOptimizerDev.Tests
{
    public class QualityPolicyTests
    {
        private static readonly QualityProfile Profile = new QualityProfile();
        private static readonly ColorQualityPolicy ColorPolicy = new ColorQualityPolicy();

        internal static MipColorMetrics Mip(int level, int size, double mean, double p99, double? ssim = 0.999, double? tileSsim = 0.99)
        {
            return new MipColorMetrics
            {
                MipLevel = level,
                Width = size,
                Height = size,
                MeanDeltaE = mean,
                P95DeltaE = p99,
                P99DeltaE = p99,
                MaxDeltaE = p99,
                Ssim = ssim,
                MinTileSsim = tileSsim,
                MaxTileMeanDeltaE = mean,
                TileSize = tileSsim.HasValue ? 64 : 0,
            };
        }

        internal static CandidateMetrics Color(params MipColorMetrics[] mips)
        {
            CandidateMetrics metrics = new CandidateMetrics { Status = CandidateEvaluationStatus.Evaluated, Usage = TextureUsage.Color };
            metrics.ColorMips.AddRange(mips);
            return metrics;
        }

        private static readonly CandidateMetrics GoodBaseline = Color(Mip(0, 256, 0.3, 2.0, 0.999), Mip(1, 4, 0.5, 2.0, null, null));

        [Test]
        public void Color_AllWithinThresholds_Passes()
        {
            PolicyVerdict verdict = ColorPolicy.Evaluate(Color(Mip(0, 256, 0.6, 2.4, 0.998), Mip(1, 4, 0.6, 2.2, null, null)), GoodBaseline, Profile);
            Assert.AreEqual(PolicyOutcome.Pass, verdict.Outcome, string.Join("\n", verdict.Reasons));
        }

        [Test]
        public void Color_ExactlyAtThresholds_Passes()
        {
            // 浮動小数の誤差で境界上の差（例: 0.982 - 0.98）が閾値をわずかに超えないよう、相対条件は境界の内側にする。
            CandidateMetrics baseline = Color(Mip(0, 256, 0.5, 4.6, 0.9815, 0.99));
            CandidateMetrics candidate = Color(Mip(0, 256, 1.0, 5.0, 0.98, 0.95));
            Assert.AreEqual(PolicyOutcome.Pass, ColorPolicy.Evaluate(candidate, baseline, Profile).Outcome);
        }

        [TestCase(0.5, 2.0, 0.979, 0.99, TestName = "絶対 SSIM 未満")]
        [TestCase(1.01, 2.0, 0.999, 0.99, TestName = "平均 ΔE 超過")]
        [TestCase(0.5, 5.01, 0.999, 0.99, TestName = "p99 ΔE 超過")]
        [TestCase(0.5, 2.0, 0.999, 0.949, TestName = "局所タイル SSIM 未満")]
        [TestCase(0.5, 2.0, 0.9969, 0.99, TestName = "現行比 SSIM 低下超過")]
        [TestCase(0.5, 2.51, 0.999, 0.99, TestName = "現行比 p99 増加超過")]
        public void Color_ThresholdViolation_Fails(double mean, double p99, double ssim, double tileSsim)
        {
            CandidateMetrics baseline = Color(Mip(0, 256, 0.3, 2.0, 0.999));
            PolicyVerdict verdict = ColorPolicy.Evaluate(Color(Mip(0, 256, mean, p99, ssim, tileSsim)), baseline, Profile);
            Assert.AreEqual(PolicyOutcome.Fail, verdict.Outcome);
            Assert.IsNotEmpty(verdict.Reasons);
        }

        [Test]
        public void Profiles_AreOrderedFromStrictToLoose()
        {
            QualityProfile[] ordered = { QualityProfile.CreateStrict(), QualityProfile.CreateStandard(), QualityProfile.CreateLoose() };
            for (int i = 1; i < ordered.Length; i++)
            {
                QualityProfile stricter = ordered[i - 1];
                QualityProfile looser = ordered[i];
                string pair = $"{stricter.ProfileId} → {looser.ProfileId}";

                // 下限は緩いほど小さく、上限は緩いほど大きい（同じ値は許す）。
                Assert.GreaterOrEqual(stricter.ColorSsimMin, looser.ColorSsimMin, pair);
                Assert.GreaterOrEqual(stricter.ColorTileSsimMin, looser.ColorTileSsimMin, pair);
                Assert.LessOrEqual(stricter.ColorMeanDeltaEMax, looser.ColorMeanDeltaEMax, pair);
                Assert.LessOrEqual(stricter.ColorP99DeltaEMax, looser.ColorP99DeltaEMax, pair);
                Assert.LessOrEqual(stricter.ColorSsimDropMax, looser.ColorSsimDropMax, pair);
                Assert.LessOrEqual(stricter.ColorP99IncreaseMax, looser.ColorP99IncreaseMax, pair);
                Assert.LessOrEqual(stricter.AlphaMaeMax, looser.AlphaMaeMax, pair);
                Assert.LessOrEqual(stricter.AlphaP99Max, looser.AlphaP99Max, pair);
                Assert.LessOrEqual(stricter.AlphaP99IncreaseMax, looser.AlphaP99IncreaseMax, pair);
                Assert.LessOrEqual(stricter.AlphaMismatchRateMax, looser.AlphaMismatchRateMax, pair);
                Assert.LessOrEqual(stricter.AlphaAreaDifferenceMaxPp, looser.AlphaAreaDifferenceMaxPp, pair);
                Assert.LessOrEqual(stricter.SmallMipMeanDeltaEIncreaseMax, looser.SmallMipMeanDeltaEIncreaseMax, pair);
            }

            Assert.AreEqual("Standard", QualityProfile.Create(default).ProfileId, "既定（enum の 0）は Standard");
        }

        [Test]
        public void JudgeTopMipOnly_IgnoresLowerMips()
        {
            // mip 0 は合格、mip 1（128x128）は平均 ΔE と SSIM が閾値外。
            CandidateMetrics baseline = Color(Mip(0, 256, 0.3, 2.0, 0.999), Mip(1, 128, 0.3, 2.0, 0.999));
            CandidateMetrics candidate = Color(Mip(0, 256, 0.6, 2.4, 0.998), Mip(1, 128, 1.5, 2.4, 0.97));

            QualityProfile topOnly = new QualityProfile();
            Assert.IsTrue(topOnly.JudgeTopMipOnly, "当面の既定は mip 0 だけで判定する。");
            PolicyVerdict verdict = ColorPolicy.Evaluate(candidate, baseline, topOnly);
            Assert.AreEqual(PolicyOutcome.Pass, verdict.Outcome, string.Join("\n", verdict.Reasons));

            QualityProfile allMips = new QualityProfile();
            allMips.JudgeTopMipOnly = false;
            Assert.AreEqual(PolicyOutcome.Fail, ColorPolicy.Evaluate(candidate, baseline, allMips).Outcome);
        }

        [Test]
        public void JudgeTopMipOnly_BaselineIgnoresLowerMips()
        {
            CandidateMetrics baseline = Color(Mip(0, 256, 0.3, 2.0, 0.999), Mip(1, 128, 1.5, 2.0, 0.97));

            Assert.AreEqual(PolicyOutcome.Pass, ColorPolicy.CheckBaseline(baseline, new QualityProfile()).Outcome);

            QualityProfile allMips = new QualityProfile();
            allMips.JudgeTopMipOnly = false;
            Assert.AreEqual(PolicyOutcome.Fail, ColorPolicy.CheckBaseline(baseline, allMips).Outcome);
        }

        [Test]
        public void SmallMip_OnlyRelativeToBaseline()
        {
            // 4x4 の mip は絶対閾値（平均 ΔE ≤ 1.0）を適用せず、現行比のみ。
            CandidateMetrics baseline = Color(Mip(0, 4, 2.8, 6.0, null, null));
            Assert.AreEqual(PolicyOutcome.Pass, ColorPolicy.Evaluate(Color(Mip(0, 4, 3.2, 6.4, null, null)), baseline, Profile).Outcome);
            Assert.AreEqual(PolicyOutcome.Fail, ColorPolicy.Evaluate(Color(Mip(0, 4, 3.4, 6.4, null, null)), baseline, Profile).Outcome, "平均 ΔE の増加 0.6 > 0.5");
            Assert.AreEqual(PolicyOutcome.Fail, ColorPolicy.Evaluate(Color(Mip(0, 4, 3.0, 6.6, null, null)), baseline, Profile).Outcome, "p99 の増加 0.6 > 0.5");
        }

        [Test]
        public void Baseline_BelowAbsolute_IsReported()
        {
            Assert.AreEqual(PolicyOutcome.Fail, ColorPolicy.CheckBaseline(Color(Mip(0, 256, 0.3, 2.0, 0.97)), Profile).Outcome);
            Assert.AreEqual(PolicyOutcome.Pass, ColorPolicy.CheckBaseline(GoodBaseline, Profile).Outcome);
        }

        [Test]
        public void MipCountMismatchOrFailure_IsUndeterminable()
        {
            Assert.AreEqual(PolicyOutcome.Undeterminable, ColorPolicy.Evaluate(Color(Mip(0, 256, 0.3, 2.0)), GoodBaseline, Profile).Outcome);
            CandidateMetrics failed = CandidateMetrics.CreateFailed(default, 0, TextureUsage.Color, "形式不一致");
            Assert.AreEqual(PolicyOutcome.Undeterminable, ColorPolicy.Evaluate(failed, GoodBaseline, Profile).Outcome);
        }

        [Test]
        public void Alpha_CutoffUnknown_SkipsClassificationChecks()
        {
            CandidateMetrics baseline = Alpha(0.002, 0.01, 0.001);
            CandidateMetrics candidate = Alpha(0.005, 0.015, 0.02); // 不一致率 2% は cutoff 既知なら不合格

            PolicyVerdict unknown = new AlphaQualityPolicy(new double[0]).Evaluate(candidate, baseline, Profile);
            Assert.AreEqual(PolicyOutcome.Pass, unknown.Outcome, string.Join("\n", unknown.Reasons));

            PolicyVerdict known = new AlphaQualityPolicy(new[] { 0.5 }).Evaluate(candidate, baseline, Profile);
            Assert.AreEqual(PolicyOutcome.Fail, known.Outcome);
        }

        [Test]
        public void Alpha_WorseMismatchThanBaseline_IsUndeterminable()
        {
            CandidateMetrics baseline = Alpha(0.002, 0.01, 0.001);
            CandidateMetrics candidate = Alpha(0.003, 0.015, 0.003); // 0.3% は閾値内だが現行より悪化
            PolicyVerdict verdict = new AlphaQualityPolicy(new[] { 0.5 }).Evaluate(candidate, baseline, Profile);
            Assert.AreEqual(PolicyOutcome.Undeterminable, verdict.Outcome, string.Join("\n", verdict.Reasons));
        }

        [Test]
        public void Alpha_MaeAboveThreshold_Fails()
        {
            CandidateMetrics baseline = Alpha(0.002, 0.01, 0.0);
            PolicyVerdict verdict = new AlphaQualityPolicy(new double[0]).Evaluate(Alpha(0.02, 0.04, 0.0), baseline, Profile);
            Assert.AreEqual(PolicyOutcome.Fail, verdict.Outcome);
        }

        [Test]
        public void JudgeTopMipOnly_Alpha_IgnoresLowerMips()
        {
            CandidateMetrics baseline = Alpha(0.002, 0.01, 0.0);
            baseline.AlphaMips.Add(AlphaMip(1, 0.002, 0.01));
            CandidateMetrics candidate = Alpha(0.003, 0.015, 0.0);
            candidate.AlphaMips.Add(AlphaMip(1, 0.05, 0.2)); // mip 1 のアルファ MAE・p99 が閾値外

            AlphaQualityPolicy policy = new AlphaQualityPolicy(new[] { 0.5 });
            PolicyVerdict verdict = policy.Evaluate(candidate, baseline, new QualityProfile());
            Assert.AreEqual(PolicyOutcome.Pass, verdict.Outcome, string.Join("\n", verdict.Reasons));

            QualityProfile allMips = new QualityProfile();
            allMips.JudgeTopMipOnly = false;
            Assert.AreEqual(PolicyOutcome.Fail, policy.Evaluate(candidate, baseline, allMips).Outcome);
        }

        private static MipAlphaMetrics AlphaMip(int level, double mae, double p99)
        {
            MipAlphaMetrics mip = new MipAlphaMetrics { MipLevel = level, Width = 128, Height = 128, AlphaMae = mae, AlphaP99 = p99, AlphaMax = p99 };
            mip.Cutoffs.Add(new CutoffMetrics { Cutoff = 0.5, MismatchRate = 0.0, AreaDifferencePp = 0.1 });
            mip.Composites.Add(new CompositeMetrics { Background = "sRGB0", Color = Mip(level, 128, 0.3, 2.0) });
            return mip;
        }

        private static CandidateMetrics Alpha(double mae, double p99, double mismatch)
        {
            MipAlphaMetrics mip = new MipAlphaMetrics { MipLevel = 0, Width = 256, Height = 256, AlphaMae = mae, AlphaP99 = p99, AlphaMax = p99 };
            mip.Cutoffs.Add(new CutoffMetrics { Cutoff = 0.5, MismatchRate = mismatch, AreaDifferencePp = 0.1 });
            mip.Composites.Add(new CompositeMetrics { Background = "sRGB0", Color = Mip(0, 256, 0.3, 2.0) });
            CandidateMetrics metrics = new CandidateMetrics { Status = CandidateEvaluationStatus.Evaluated, Usage = TextureUsage.ColorWithAlpha };
            metrics.AlphaMips.Add(mip);
            return metrics;
        }
    }
}
