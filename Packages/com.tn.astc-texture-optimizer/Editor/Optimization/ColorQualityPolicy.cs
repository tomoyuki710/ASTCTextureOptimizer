using System;
using System.Collections.Generic;
using System.Globalization;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 不透明の色テクスチャの判定（仕様第6.2節、第6.6節、第6.7節）。
    /// </summary>
    public sealed class ColorQualityPolicy : IQualityPolicy
    {
        public PolicyVerdict CheckBaseline(CandidateMetrics baseline, QualityProfile profile)
        {
            PolicyVerdict verdict = new PolicyVerdict();
            if (baseline.Status != CandidateEvaluationStatus.Evaluated)
            {
                verdict.MarkUndeterminable(Loc.Text("現行の評価に失敗: ", "Failed to evaluate the current settings: ") + baseline.FailureReason);
                return verdict;
            }

            foreach (MipColorMetrics mip in baseline.ColorMips)
            {
                if (ColorChecks.IsJudgedMip(mip.MipLevel, profile))
                {
                    ColorChecks.CheckAbsolute(mip, profile, Loc.Text($"現行 mip {mip.MipLevel}", $"Current mip {mip.MipLevel}"), verdict);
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

            if (candidate.ColorMips.Count != baseline.ColorMips.Count)
            {
                verdict.MarkUndeterminable(Loc.Text("現行と mip 数が異なる", "The mip count differs from the current settings"));
                return verdict;
            }

            for (int i = 0; i < candidate.ColorMips.Count; i++)
            {
                if (!ColorChecks.IsJudgedMip(candidate.ColorMips[i].MipLevel, profile))
                {
                    continue;
                }

                ColorChecks.Check(candidate.ColorMips[i], baseline.ColorMips[i], profile, $"mip {i}", verdict);
            }

            return verdict;
        }

        public double[] GetRankKey(CandidateMetrics candidate)
        {
            return ColorChecks.GetRankKey(candidate.ColorMips);
        }
    }

    /// <summary>色指標の閾値判定（不透明の色、およびアルファ合成結果の色に共通）。</summary>
    public static class ColorChecks
    {
        /// <summary>合否の判定に使う mip か（<see cref="QualityProfile.JudgeTopMipOnly"/> なら mip 0 だけ）。</summary>
        public static bool IsJudgedMip(int mipLevel, QualityProfile profile)
        {
            return !profile.JudgeTopMipOnly || mipLevel == 0;
        }

        public static bool IsAbsoluteMip(int width, int height, QualityProfile profile)
        {
            return Math.Min(width, height) >= profile.AbsoluteThresholdMinimumSide;
        }

        /// <summary>絶対閾値（小さい mip では適用しない）と現行比の閾値をまとめて判定する。</summary>
        public static void Check(MipColorMetrics candidate, MipColorMetrics baseline, QualityProfile profile, LocText label, PolicyVerdict verdict)
        {
            bool isAbsoluteMip = IsAbsoluteMip(candidate.Width, candidate.Height, profile);
            if (isAbsoluteMip)
            {
                CheckAbsolute(candidate, profile, label, verdict);
                CheckRelative(candidate, baseline, profile, label, verdict);
            }
            else
            {
                // 小さい mip は指標が不安定なため、現行との差だけを確認する（仕様第6.6節）。
                double meanIncrease = candidate.MeanDeltaE - baseline.MeanDeltaE;
                if (meanIncrease > profile.SmallMipMeanDeltaEIncreaseMax)
                {
                    verdict.Fail(label + Loc.Text(
                        $"（小 mip）: 平均 ΔE の現行比増加 {Format(meanIncrease)} > {Format(profile.SmallMipMeanDeltaEIncreaseMax)}",
                        $" (small mip): mean ΔE increase vs. current {Format(meanIncrease)} > {Format(profile.SmallMipMeanDeltaEIncreaseMax)}"));
                }

                double p99Increase = candidate.P99DeltaE - baseline.P99DeltaE;
                if (p99Increase > profile.ColorP99IncreaseMax)
                {
                    verdict.Fail(label + Loc.Text(
                        $"（小 mip）: p99 ΔE の現行比増加 {Format(p99Increase)} > {Format(profile.ColorP99IncreaseMax)}",
                        $" (small mip): p99 ΔE increase vs. current {Format(p99Increase)} > {Format(profile.ColorP99IncreaseMax)}"));
                }
            }

            bool isEdgeRisk = candidate.HighEdgeTileCount > 0;
            if (isEdgeRisk && candidate.MipLevel == 0)
            {
                // 使う人に見せる文なので、指標名・mip 番号・タイル数は書かない（同じ文は呼び出し側で 1 つにまとめられる）。
                verdict.Warnings.Add(Loc.Text(
                    "文字や細い線、くっきりした境目が多い画像のため、数値の評価では劣化を見落とす可能性がある（「比較」で目で確認することを推奨）",
                    "The image has many letters, thin lines or sharp edges, so the numeric evaluation may miss degradation (checking it visually in \"Compare\" is recommended)"));
            }
        }

        public static void CheckAbsolute(MipColorMetrics metrics, QualityProfile profile, LocText label, PolicyVerdict verdict)
        {
            if (!IsAbsoluteMip(metrics.Width, metrics.Height, profile))
            {
                return;
            }

            if (metrics.Ssim.HasValue && metrics.Ssim.Value < profile.ColorSsimMin)
            {
                verdict.Fail(label + $": SSIM {Format(metrics.Ssim.Value)} < {Format(profile.ColorSsimMin)}");
            }

            if (metrics.MeanDeltaE > profile.ColorMeanDeltaEMax)
            {
                verdict.Fail(label + Loc.Text(
                    $": 平均 ΔE2000 {Format(metrics.MeanDeltaE)} > {Format(profile.ColorMeanDeltaEMax)}",
                    $": mean ΔE2000 {Format(metrics.MeanDeltaE)} > {Format(profile.ColorMeanDeltaEMax)}"));
            }

            if (metrics.P99DeltaE > profile.ColorP99DeltaEMax)
            {
                verdict.Fail(label + $": p99 ΔE2000 {Format(metrics.P99DeltaE)} > {Format(profile.ColorP99DeltaEMax)}");
            }

            if (metrics.MinTileSsim.HasValue && metrics.MinTileSsim.Value < profile.ColorTileSsimMin)
            {
                verdict.Fail(label + Loc.Text(
                    $": 局所タイル SSIM {Format(metrics.MinTileSsim.Value)} < {Format(profile.ColorTileSsimMin)}（タイル {metrics.TileSize}px）",
                    $": local tile SSIM {Format(metrics.MinTileSsim.Value)} < {Format(profile.ColorTileSsimMin)} (tile {metrics.TileSize}px)"));
            }
        }

        private static void CheckRelative(MipColorMetrics candidate, MipColorMetrics baseline, QualityProfile profile, LocText label, PolicyVerdict verdict)
        {
            bool hasBothSsim = candidate.Ssim.HasValue && baseline.Ssim.HasValue;
            if (hasBothSsim)
            {
                double drop = baseline.Ssim.Value - candidate.Ssim.Value;
                if (drop > profile.ColorSsimDropMax)
                {
                    verdict.Fail(label + Loc.Text(
                        $": SSIM の現行比低下 {Format(drop)} > {Format(profile.ColorSsimDropMax)}",
                        $": SSIM drop vs. current {Format(drop)} > {Format(profile.ColorSsimDropMax)}"));
                }
            }

            double p99Increase = candidate.P99DeltaE - baseline.P99DeltaE;
            if (p99Increase > profile.ColorP99IncreaseMax)
            {
                verdict.Fail(label + Loc.Text(
                    $": p99 ΔE2000 の現行比増加 {Format(p99Increase)} > {Format(profile.ColorP99IncreaseMax)}",
                    $": p99 ΔE2000 increase vs. current {Format(p99Increase)} > {Format(profile.ColorP99IncreaseMax)}"));
            }
        }

        /// <summary>順位キー: 最悪局所誤差 → p99 → 平均 ΔE（mip 0）→ SSIM（mip 0、高いほど良い）。</summary>
        public static double[] GetRankKey(IReadOnlyList<MipColorMetrics> mips)
        {
            double worstLocal = 0;
            double worstP99 = 0;
            foreach (MipColorMetrics mip in mips)
            {
                worstLocal = Math.Max(worstLocal, mip.MaxTileMeanDeltaE ?? mip.MeanDeltaE);
                worstP99 = Math.Max(worstP99, mip.P99DeltaE);
            }

            double mean = mips.Count > 0 ? mips[0].MeanDeltaE : 0;
            double ssim = mips.Count > 0 ? mips[0].Ssim ?? 1.0 : 1.0;
            return new[] { worstLocal, worstP99, mean, -ssim };
        }

        public static string Format(double value)
        {
            return value.ToString("0.####", CultureInfo.InvariantCulture);
        }
    }
}
