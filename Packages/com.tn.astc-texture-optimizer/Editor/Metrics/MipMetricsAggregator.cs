using System;
using System.Collections.Generic;
using UnityEditor;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 参照（非圧縮インポート結果）の前処理済みデータ。候補ごとに再計算しない。
    /// </summary>
    public sealed class PreparedReference
    {
        /// <param name="normalEncoding">Android の Normal Map Encoding（NormalMap 用途の復号に使う。それ以外の用途では無視）。</param>
        public PreparedReference(TextureUsage usage, IReadOnlyList<DecodedMip> mips, MetricsParameters parameters, NormalMapEncoding normalEncoding = NormalMapEncoding.DXT5nm)
        {
            Usage = usage;
            Mips = mips;
            Parameters = parameters;
            NormalEncoding = normalEncoding;
            Opaque = new List<PreparedColorImage>();
            Composites = new List<PreparedColorImage[]>();
            Normals = new List<DecodedNormals>();

            foreach (DecodedMip mip in mips)
            {
                if (usage == TextureUsage.LinearData)
                {
                    // 格納値をそのまま比べるので前処理は不要。
                    continue;
                }

                if (usage == TextureUsage.NormalMap)
                {
                    NormalLayoutProblem = NormalLayoutProblem ?? NormalDecoding.CheckReferenceLayout(mip, normalEncoding);
                    Normals.Add(NormalDecoding.Decode(mip, normalEncoding));
                    continue;
                }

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

        public NormalMapEncoding NormalEncoding { get; }

        /// <summary>NormalMap 用途の参照を復号した法線（mip 順）。</summary>
        public List<DecodedNormals> Normals { get; }

        /// <summary>法線マップの参照の並びが想定と違うときの理由（問題が無ければ null）。あれば評価しない。</summary>
        public LocText NormalLayoutProblem { get; }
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
                throw new InvalidOperationException(Loc.T("NotApplicable の用途は評価しない。", "The NotApplicable usage is not evaluated."));
            }

            if (candidateMips.Count != reference.Mips.Count)
            {
                return CandidateMetrics.CreateFailed(
                    candidate,
                    payloadBytes,
                    reference.Usage,
                    Loc.Text($"mip 数が参照と異なる（{candidateMips.Count} != {reference.Mips.Count}）", $"The mip count differs from the reference ({candidateMips.Count} != {reference.Mips.Count})"));
            }

            if (reference.NormalLayoutProblem != null)
            {
                return CandidateMetrics.CreateFailed(candidate, payloadBytes, reference.Usage, reference.NormalLayoutProblem);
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
                    return CandidateMetrics.CreateFailed(candidate, payloadBytes, reference.Usage, Loc.Text($"mip {mip} の寸法が参照と異なる", $"The dimensions of mip {mip} differ from the reference"));
                }

                if (reference.Usage == TextureUsage.NormalMap)
                {
                    MetricsProfiling.NormalDecode.Begin();
                    DecodedNormals candidateNormals = NormalDecoding.Decode(candidateMip, reference.NormalEncoding);
                    MetricsProfiling.NormalDecode.End();
                    MetricsProfiling.Normal.Begin();
                    metrics.NormalMips.Add(NormalMetrics.Evaluate(reference.Normals[mip], candidateNormals, mip, reference.Parameters));
                    MetricsProfiling.Normal.End();
                }
                else if (reference.Usage == TextureUsage.LinearData)
                {
                    MetricsProfiling.Channel.Begin();
                    metrics.ChannelMips.Add(ChannelMetrics.Evaluate(referenceMip, candidateMip, mip, reference.Parameters));
                    MetricsProfiling.Channel.End();
                }
                else if (reference.Usage == TextureUsage.ColorWithAlpha)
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
