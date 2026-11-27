using System;
using System.Collections.Generic;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 参照（非圧縮インポート結果）の前処理済みデータ。候補ごとに再計算しない。
    /// </summary>
    public sealed class PreparedReference
    {
        public PreparedReference(TextureUsage usage, IReadOnlyList<DecodedMip> mips, MetricsParameters parameters)
        {
            Usage = usage;
            Mips = mips;
            Parameters = parameters;
            Opaque = new List<PreparedColorImage>();
            Composites = new List<PreparedColorImage[]>();

            foreach (DecodedMip mip in mips)
            {
                if (usage == TextureUsage.ColorWithAlpha)
                {
                    PreparedColorImage[] composites = new PreparedColorImage[parameters.CompositeBackgrounds.Length];
                    for (int i = 0; i < composites.Length; i++)
                    {
                        composites[i] = PreparedColorImage.FromComposite(mip, parameters.CompositeBackgrounds[i]);
                    }

                    Composites.Add(composites);
                }
                else
                {
                    Opaque.Add(PreparedColorImage.FromOpaque(mip));
                }
            }
        }

        public TextureUsage Usage { get; }

        public IReadOnlyList<DecodedMip> Mips { get; }

        public MetricsParameters Parameters { get; }

        public List<PreparedColorImage> Opaque { get; }

        public List<PreparedColorImage[]> Composites { get; }
    }

    /// <summary>
    /// 全 mip を評価して CandidateMetrics にまとめる（仕様第6.6節: mip 0 のみで合格させない）。
    /// </summary>
    public static class MipMetricsAggregator
    {
        /// <param name="cutoffs">アルファの cutoff（既知 + 参考）。Color 用途では無視。</param>
        public static CandidateMetrics Evaluate(
            PreparedReference reference,
            IReadOnlyList<DecodedMip> candidateMips,
            CompressionCandidate candidate,
            long payloadBytes,
            IReadOnlyList<double> cutoffs)
        {
            if (reference.Usage == TextureUsage.NotApplicable)
            {
                throw new InvalidOperationException("NotApplicable の用途は評価しない。");
            }

            if (candidateMips.Count != reference.Mips.Count)
            {
                return CandidateMetrics.CreateFailed(candidate, payloadBytes, reference.Usage, $"mip 数が参照と異なる（{candidateMips.Count} != {reference.Mips.Count}）");
            }

            CandidateMetrics metrics = new CandidateMetrics
            {
                Candidate = candidate,
                PayloadBytes = payloadBytes,
                Status = CandidateEvaluationStatus.Evaluated,
                Usage = reference.Usage,
            };

            for (int mip = 0; mip < candidateMips.Count; mip++)
            {
                DecodedMip candidateMip = candidateMips[mip];
                DecodedMip referenceMip = reference.Mips[mip];
                if (candidateMip.Width != referenceMip.Width || candidateMip.Height != referenceMip.Height)
                {
                    return CandidateMetrics.CreateFailed(candidate, payloadBytes, reference.Usage, $"mip {mip} の寸法が参照と異なる");
                }

                if (reference.Usage == TextureUsage.ColorWithAlpha)
                {
                    metrics.AlphaMips.Add(AlphaMetrics.Evaluate(referenceMip, candidateMip, reference.Composites[mip], mip, cutoffs, reference.Parameters));
                }
                else
                {
                    PreparedColorImage prepared = PreparedColorImage.FromOpaque(candidateMip);
                    metrics.ColorMips.Add(ColorMetrics.Evaluate(reference.Opaque[mip], prepared, mip, reference.Parameters));
                }
            }

            return metrics;
        }
    }
}
