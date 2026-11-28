using System;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// データ用テクスチャ（sRGB オフ）の判定（仕様第6.4節、第6.7節 Mask）。R・G・B・A のどのチャンネルも、
    /// MAE・p99・局所タイルの MAE の絶対閾値と、今の設定と比べた p99 の増加を満たすこと。
    /// 二値に近いチャンネル（Metallic など）は、0.5 を境にした分類の不一致率も見る。
    /// </summary>
    public sealed class LinearDataQualityPolicy : IQualityPolicy
    {
        public PolicyVerdict CheckBaseline(CandidateMetrics baseline, QualityProfile profile)
        {
            PolicyVerdict verdict = new PolicyVerdict();
            if (baseline.Status != CandidateEvaluationStatus.Evaluated)
            {
                verdict.MarkUndeterminable(Loc.Text("現行の評価に失敗: ", "Failed to evaluate the current settings: ") + baseline.FailureReason);
                return verdict;
            }

            foreach (MipChannelMetrics mip in baseline.ChannelMips)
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

            if (candidate.ChannelMips.Count != baseline.ChannelMips.Count)
            {
                verdict.MarkUndeterminable(Loc.Text("現行と mip 数が異なる", "The mip count differs from the current settings"));
                return verdict;
            }

            for (int i = 0; i < candidate.ChannelMips.Count; i++)
            {
                MipChannelMetrics mip = candidate.ChannelMips[i];
                if (!ColorChecks.IsJudgedMip(mip.MipLevel, profile))
                {
                    continue;
                }

                MipChannelMetrics baselineMip = baseline.ChannelMips[i];
                if (mip.Channels.Count != baselineMip.Channels.Count)
                {
                    verdict.MarkUndeterminable(Loc.Text($"mip {i}: チャンネル数が現行と異なる", $"mip {i}: the channel count differs from the current settings"));
                    continue;
                }

                LocText label = $"mip {i}";
                CheckAbsolute(mip, profile, label, verdict);
                for (int c = 0; c < mip.Channels.Count; c++)
                {
                    ChannelErrorMetrics channel = mip.Channels[c];
                    double p99Increase = channel.P99 - baselineMip.Channels[c].P99;
                    if (p99Increase > profile.ChannelP99IncreaseMax)
                    {
                        verdict.Fail(label + Loc.Text(
                            $" {ChannelMetrics.GetChannelName(channel.Channel)}: p99 の現行比増加 {ColorChecks.Format(p99Increase)} > {ColorChecks.Format(profile.ChannelP99IncreaseMax)}",
                            $" {ChannelMetrics.GetChannelName(channel.Channel)}: p99 increase vs. current {ColorChecks.Format(p99Increase)} > {ColorChecks.Format(profile.ChannelP99IncreaseMax)}"));
                    }
                }
            }

            return verdict;
        }

        /// <summary>順位キー: 全チャンネルの最悪局所 MAE → 最悪 p99 → 最悪 MAE（mip 0）。</summary>
        public double[] GetRankKey(CandidateMetrics candidate)
        {
            double worstTile = 0;
            double worstP99 = 0;
            foreach (MipChannelMetrics mip in candidate.ChannelMips)
            {
                foreach (ChannelErrorMetrics channel in mip.Channels)
                {
                    worstTile = Math.Max(worstTile, channel.MaxTileMae ?? channel.Mae);
                    worstP99 = Math.Max(worstP99, channel.P99);
                }
            }

            double worstMae = 0;
            if (candidate.ChannelMips.Count > 0)
            {
                foreach (ChannelErrorMetrics channel in candidate.ChannelMips[0].Channels)
                {
                    worstMae = Math.Max(worstMae, channel.Mae);
                }
            }

            return new[] { worstTile, worstP99, worstMae };
        }

        private static void CheckAbsolute(MipChannelMetrics mip, QualityProfile profile, LocText label, PolicyVerdict verdict)
        {
            if (!ColorChecks.IsAbsoluteMip(mip.Width, mip.Height, profile))
            {
                return;
            }

            foreach (ChannelErrorMetrics channel in mip.Channels)
            {
                LocText channelLabel = label + $" {ChannelMetrics.GetChannelName(channel.Channel)}";
                if (channel.Mae > profile.ChannelMaeMax)
                {
                    verdict.Fail(channelLabel + $": MAE {ColorChecks.Format(channel.Mae)} > {ColorChecks.Format(profile.ChannelMaeMax)}");
                }

                if (channel.P99 > profile.ChannelP99Max)
                {
                    verdict.Fail(channelLabel + $": p99 {ColorChecks.Format(channel.P99)} > {ColorChecks.Format(profile.ChannelP99Max)}");
                }

                bool isTileOver = channel.MaxTileMae.HasValue && channel.MaxTileMae.Value > profile.ChannelTileMaeMax;
                if (isTileOver)
                {
                    verdict.Fail(channelLabel + Loc.Text(
                        $": 局所タイルの MAE {ColorChecks.Format(channel.MaxTileMae.Value)} > {ColorChecks.Format(profile.ChannelTileMaeMax)}（タイル {mip.TileSize}px）",
                        $": local tile MAE {ColorChecks.Format(channel.MaxTileMae.Value)} > {ColorChecks.Format(profile.ChannelTileMaeMax)} (tile {mip.TileSize}px)"));
                }

                bool isMismatchOver = channel.IsBinary && channel.MismatchRate > profile.ChannelMismatchRateMax;
                if (isMismatchOver)
                {
                    verdict.Fail(channelLabel + Loc.Text(
                        $": 0.5 を境にした分類の不一致率 {ColorChecks.Format(channel.MismatchRate * 100)}% > {ColorChecks.Format(profile.ChannelMismatchRateMax * 100)}%",
                        $": mismatch rate of the classification at 0.5 {ColorChecks.Format(channel.MismatchRate * 100)}% > {ColorChecks.Format(profile.ChannelMismatchRateMax * 100)}%"));
                }
            }
        }
    }
}
