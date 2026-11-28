using System;
using System.Collections.Generic;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// アルファ付き色テクスチャの判定（仕様第6.5節、第6.7節 Alpha/Cutout）。
    /// cutoff が既知の場合のみ分類不一致・面積差を判定に使う。cutoff 不明の場合は半透明としての判定のみ行う。
    /// マテリアルからの cutoff の取得は当面行わない（2026-11-28 のユーザー判断）ため、通常は半透明としての判定になり、
    /// 要確認にはしない（カットアウトで使う場合の境界の変化は判定していない）。
    /// </summary>
    public sealed class AlphaQualityPolicy : IQualityPolicy
    {
        private const double CutoffTolerance = 1e-9;

        private readonly IReadOnlyList<double> _knownCutoffs;

        public AlphaQualityPolicy(IReadOnlyList<double> knownCutoffs)
        {
            _knownCutoffs = knownCutoffs ?? Array.Empty<double>();
        }

        public bool HasKnownCutoff => _knownCutoffs.Count > 0;

        public PolicyVerdict CheckBaseline(CandidateMetrics baseline, QualityProfile profile)
        {
            PolicyVerdict verdict = new PolicyVerdict();
            if (baseline.Status != CandidateEvaluationStatus.Evaluated)
            {
                verdict.MarkUndeterminable(Loc.Text("現行の評価に失敗: ", "Failed to evaluate the current settings: ") + baseline.FailureReason);
                return verdict;
            }

            foreach (MipAlphaMetrics mip in baseline.AlphaMips)
            {
                if (!ColorChecks.IsJudgedMip(mip.MipLevel, profile))
                {
                    continue;
                }

                LocText label = Loc.Text($"現行 mip {mip.MipLevel}", $"Current mip {mip.MipLevel}");
                CheckAlphaAbsolute(mip, profile, label, verdict);
                CheckCutoffsAbsolute(mip, profile, label, verdict);
                foreach (CompositeMetrics composite in mip.Composites)
                {
                    ColorChecks.CheckAbsolute(composite.Color, profile, label + Loc.Text($" 合成({composite.Background})", $" composite ({composite.Background})"), verdict);
                }
            }

            return verdict;
        }

        public PolicyVerdict Evaluate(CandidateMetrics candidate, CandidateMetrics baseline, QualityProfile profile)
        {
            PolicyVerdict verdict = new PolicyVerdict();
            if (candidate.Status != CandidateEvaluationStatus.Evaluated)
            {
                verdict.MarkUndeterminable(Loc.Text("評価失敗: ", "Evaluation failed: ") + candidate.FailureReason);
                return verdict;
            }

            if (candidate.AlphaMips.Count != baseline.AlphaMips.Count)
            {
                verdict.MarkUndeterminable(Loc.Text("現行と mip 数が異なる", "The mip count differs from the current settings"));
                return verdict;
            }

            for (int i = 0; i < candidate.AlphaMips.Count; i++)
            {
                MipAlphaMetrics mip = candidate.AlphaMips[i];
                if (!ColorChecks.IsJudgedMip(mip.MipLevel, profile))
                {
                    continue;
                }

                MipAlphaMetrics baselineMip = baseline.AlphaMips[i];
                LocText label = $"mip {i}";

                CheckAlphaAbsolute(mip, profile, label, verdict);
                double p99Increase = mip.AlphaP99 - baselineMip.AlphaP99;
                if (p99Increase > profile.AlphaP99IncreaseMax)
                {
                    verdict.Fail(label + Loc.Text(
                        $": アルファ p99 の現行比増加 {ColorChecks.Format(p99Increase)} > {ColorChecks.Format(profile.AlphaP99IncreaseMax)}",
                        $": alpha p99 increase vs. current {ColorChecks.Format(p99Increase)} > {ColorChecks.Format(profile.AlphaP99IncreaseMax)}"));
                }

                CheckCutoffsAbsolute(mip, profile, label, verdict);
                CheckCutoffsRelative(mip, baselineMip, label, verdict);

                if (mip.Composites.Count != baselineMip.Composites.Count)
                {
                    verdict.MarkUndeterminable(label + Loc.Text(": 合成背景の数が現行と異なる", ": the number of composite backgrounds differs from the current settings"));
                    continue;
                }

                for (int c = 0; c < mip.Composites.Count; c++)
                {
                    CompositeMetrics composite = mip.Composites[c];
                    ColorChecks.Check(composite.Color, baselineMip.Composites[c].Color, profile, label + Loc.Text($" 合成({composite.Background})", $" composite ({composite.Background})"), verdict);
                }
            }

            return verdict;
        }

        /// <summary>順位キー: 最悪局所アルファ誤差 → アルファ p99 → 合成の最悪局所 ΔE → 合成 p99 → 合成 SSIM。</summary>
        public double[] GetRankKey(CandidateMetrics candidate)
        {
            double worstTileAlpha = 0;
            double worstAlphaP99 = 0;
            double worstCompositeLocal = 0;
            double worstCompositeP99 = 0;
            double worstCompositeSsim = 1.0;
            foreach (MipAlphaMetrics mip in candidate.AlphaMips)
            {
                worstTileAlpha = Math.Max(worstTileAlpha, mip.MaxTileAlphaMae ?? mip.AlphaMae);
                worstAlphaP99 = Math.Max(worstAlphaP99, mip.AlphaP99);
                foreach (CompositeMetrics composite in mip.Composites)
                {
                    double[] key = ColorChecks.GetRankKey(new[] { composite.Color });
                    worstCompositeLocal = Math.Max(worstCompositeLocal, key[0]);
                    worstCompositeP99 = Math.Max(worstCompositeP99, key[1]);
                    if (mip.MipLevel == 0)
                    {
                        worstCompositeSsim = Math.Min(worstCompositeSsim, -key[3]);
                    }
                }
            }

            return new[] { worstTileAlpha, worstAlphaP99, worstCompositeLocal, worstCompositeP99, -worstCompositeSsim };
        }

        private static void CheckAlphaAbsolute(MipAlphaMetrics mip, QualityProfile profile, LocText label, PolicyVerdict verdict)
        {
            if (!ColorChecks.IsAbsoluteMip(mip.Width, mip.Height, profile))
            {
                return;
            }

            if (mip.AlphaMae > profile.AlphaMaeMax)
            {
                verdict.Fail(label + Loc.Text(
                    $": アルファ MAE {ColorChecks.Format(mip.AlphaMae)} > {ColorChecks.Format(profile.AlphaMaeMax)}",
                    $": alpha MAE {ColorChecks.Format(mip.AlphaMae)} > {ColorChecks.Format(profile.AlphaMaeMax)}"));
            }

            if (mip.AlphaP99 > profile.AlphaP99Max)
            {
                verdict.Fail(label + Loc.Text(
                    $": アルファ p99 {ColorChecks.Format(mip.AlphaP99)} > {ColorChecks.Format(profile.AlphaP99Max)}",
                    $": alpha p99 {ColorChecks.Format(mip.AlphaP99)} > {ColorChecks.Format(profile.AlphaP99Max)}"));
            }
        }

        private void CheckCutoffsAbsolute(MipAlphaMetrics mip, QualityProfile profile, LocText label, PolicyVerdict verdict)
        {
            if (!ColorChecks.IsAbsoluteMip(mip.Width, mip.Height, profile))
            {
                return;
            }

            foreach (double cutoff in _knownCutoffs)
            {
                CutoffMetrics metrics = FindCutoff(mip, cutoff);
                if (metrics == null)
                {
                    verdict.MarkUndeterminable(label + Loc.Text(
                        $": cutoff {ColorChecks.Format(cutoff)} の指標がない",
                        $": no measurements for cutoff {ColorChecks.Format(cutoff)}"));
                    continue;
                }

                if (metrics.MismatchRate > profile.AlphaMismatchRateMax)
                {
                    verdict.Fail(label + Loc.Text(
                        $": cutoff {ColorChecks.Format(cutoff)} の分類不一致率 {ColorChecks.Format(metrics.MismatchRate * 100)}% > {ColorChecks.Format(profile.AlphaMismatchRateMax * 100)}%",
                        $": cutoff {ColorChecks.Format(cutoff)} classification mismatch rate {ColorChecks.Format(metrics.MismatchRate * 100)}% > {ColorChecks.Format(profile.AlphaMismatchRateMax * 100)}%"));
                }

                if (metrics.AreaDifferencePp > profile.AlphaAreaDifferenceMaxPp)
                {
                    verdict.Fail(label + Loc.Text(
                        $": cutoff {ColorChecks.Format(cutoff)} の不透明面積差 {ColorChecks.Format(metrics.AreaDifferencePp)}pp > {ColorChecks.Format(profile.AlphaAreaDifferenceMaxPp)}pp",
                        $": cutoff {ColorChecks.Format(cutoff)} opaque area difference {ColorChecks.Format(metrics.AreaDifferencePp)}pp > {ColorChecks.Format(profile.AlphaAreaDifferenceMaxPp)}pp"));
                }
            }
        }

        private void CheckCutoffsRelative(MipAlphaMetrics mip, MipAlphaMetrics baselineMip, LocText label, PolicyVerdict verdict)
        {
            foreach (double cutoff in _knownCutoffs)
            {
                CutoffMetrics metrics = FindCutoff(mip, cutoff);
                CutoffMetrics baselineMetrics = FindCutoff(baselineMip, cutoff);
                if (metrics == null || baselineMetrics == null)
                {
                    continue;
                }

                // 仕様第6.7節: 現行より悪化する場合は要確認。
                if (metrics.MismatchRate > baselineMetrics.MismatchRate)
                {
                    verdict.MarkUndeterminable(label + Loc.Text(
                        $": cutoff {ColorChecks.Format(cutoff)} の分類不一致が現行より悪化（要確認）",
                        $": cutoff {ColorChecks.Format(cutoff)} classification mismatch is worse than the current settings (check needed)"));
                }
            }
        }

        private static CutoffMetrics FindCutoff(MipAlphaMetrics mip, double cutoff)
        {
            foreach (CutoffMetrics metrics in mip.Cutoffs)
            {
                if (Math.Abs(metrics.Cutoff - cutoff) < CutoffTolerance)
                {
                    return metrics;
                }
            }

            return null;
        }
    }
}
