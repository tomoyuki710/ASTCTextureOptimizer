using System;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 法線マップの判定（仕様第6.3節、第6.7節 法線）。復号した法線の角度差の平均・p95・p99 の絶対閾値と、
    /// 今の設定と比べた p95 の増加、局所タイルの平均角度の最大を見る。復号できない画素が 1 つでもあれば不合格。
    /// 仕様はタイルの大きな誤差を「要確認」としているが、色のタイル SSIM と同じく不合格として扱う
    /// （要確認では推奨が出ず、先に進めないため。2026-11-28 の計画）。
    /// </summary>
    public sealed class NormalQualityPolicy : IQualityPolicy
    {
        public PolicyVerdict CheckBaseline(CandidateMetrics baseline, QualityProfile profile)
        {
            PolicyVerdict verdict = new PolicyVerdict();
            if (baseline.Status != CandidateEvaluationStatus.Evaluated)
            {
                verdict.MarkUndeterminable(Loc.Text("現行の評価に失敗: ", "Failed to evaluate the current settings: ") + baseline.FailureReason);
                return verdict;
            }

            foreach (MipNormalMetrics mip in baseline.NormalMips)
            {
                if (ColorChecks.IsJudgedMip(mip.MipLevel, profile))
                {
                    CheckAbsolute(mip, profile, Loc.Text($"現行 mip {mip.MipLevel}", $"Current mip {mip.MipLevel}"), verdict);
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

            if (candidate.NormalMips.Count != baseline.NormalMips.Count)
            {
                verdict.MarkUndeterminable(Loc.Text("現行と mip 数が異なる", "The mip count differs from the current settings"));
                return verdict;
            }

            for (int i = 0; i < candidate.NormalMips.Count; i++)
            {
                MipNormalMetrics mip = candidate.NormalMips[i];
                if (!ColorChecks.IsJudgedMip(mip.MipLevel, profile))
                {
                    continue;
                }

                LocText label = $"mip {i}";
                CheckAbsolute(mip, profile, label, verdict);
                double p95Increase = mip.P95Angle - baseline.NormalMips[i].P95Angle;
                if (p95Increase > profile.NormalP95IncreaseMax)
                {
                    verdict.Fail(label + Loc.Text(
                        $": 法線の角度差 p95 の現行比増加 {ColorChecks.Format(p95Increase)}° > {ColorChecks.Format(profile.NormalP95IncreaseMax)}°",
                        $": normal angle difference p95 increase vs. current {ColorChecks.Format(p95Increase)}° > {ColorChecks.Format(profile.NormalP95IncreaseMax)}°"));
                }
            }

            return verdict;
        }

        /// <summary>順位キー: 最悪局所の平均角度 → p99 → p95 → 平均（mip 0）。</summary>
        public double[] GetRankKey(CandidateMetrics candidate)
        {
            double worstTile = 0;
            double worstP99 = 0;
            double worstP95 = 0;
            foreach (MipNormalMetrics mip in candidate.NormalMips)
            {
                worstTile = Math.Max(worstTile, mip.MaxTileMeanAngle ?? mip.MeanAngle);
                worstP99 = Math.Max(worstP99, mip.P99Angle);
                worstP95 = Math.Max(worstP95, mip.P95Angle);
            }

            double mean = candidate.NormalMips.Count > 0 ? candidate.NormalMips[0].MeanAngle : 0;
            return new[] { worstTile, worstP99, worstP95, mean };
        }

        private static void CheckAbsolute(MipNormalMetrics mip, QualityProfile profile, LocText label, PolicyVerdict verdict)
        {
            if (mip.InvalidPixelCount > 0)
            {
                verdict.Fail(label + Loc.Text($": 法線として復号できない画素が {mip.InvalidPixelCount} ある", $": {mip.InvalidPixelCount} pixels cannot be decoded as normals"));
            }

            if (!ColorChecks.IsAbsoluteMip(mip.Width, mip.Height, profile))
            {
                return;
            }

            if (mip.MeanAngle > profile.NormalMeanAngleMax)
            {
                verdict.Fail(label + Loc.Text(
                    $": 法線の角度差の平均 {ColorChecks.Format(mip.MeanAngle)}° > {ColorChecks.Format(profile.NormalMeanAngleMax)}°",
                    $": mean normal angle difference {ColorChecks.Format(mip.MeanAngle)}° > {ColorChecks.Format(profile.NormalMeanAngleMax)}°"));
            }

            if (mip.P95Angle > profile.NormalP95AngleMax)
            {
                verdict.Fail(label + Loc.Text(
                    $": 法線の角度差 p95 {ColorChecks.Format(mip.P95Angle)}° > {ColorChecks.Format(profile.NormalP95AngleMax)}°",
                    $": normal angle difference p95 {ColorChecks.Format(mip.P95Angle)}° > {ColorChecks.Format(profile.NormalP95AngleMax)}°"));
            }

            if (mip.P99Angle > profile.NormalP99AngleMax)
            {
                verdict.Fail(label + Loc.Text(
                    $": 法線の角度差 p99 {ColorChecks.Format(mip.P99Angle)}° > {ColorChecks.Format(profile.NormalP99AngleMax)}°",
                    $": normal angle difference p99 {ColorChecks.Format(mip.P99Angle)}° > {ColorChecks.Format(profile.NormalP99AngleMax)}°"));
            }

            bool isTileOver = mip.MaxTileMeanAngle.HasValue && mip.MaxTileMeanAngle.Value > profile.NormalTileMeanAngleMax;
            if (isTileOver)
            {
                verdict.Fail(label + Loc.Text(
                    $": 局所タイルの法線の角度差の平均 {ColorChecks.Format(mip.MaxTileMeanAngle.Value)}° > {ColorChecks.Format(profile.NormalTileMeanAngleMax)}°（タイル {mip.TileSize}px）",
                    $": local tile mean normal angle difference {ColorChecks.Format(mip.MaxTileMeanAngle.Value)}° > {ColorChecks.Format(profile.NormalTileMeanAngleMax)}° (tile {mip.TileSize}px)"));
            }
        }
    }
}
