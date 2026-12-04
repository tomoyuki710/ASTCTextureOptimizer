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

            if (usage == TextureUsage.HdrColor)
            {
                // 露出ごとの画像は評価のときに 1 つずつ作る（全部の露出の分を同時に持つと、大きい Cube でメモリが足りなくなる）。
                Exposures = HdrExposure.SelectExposures(mips[0].Hdr);
                return;
            }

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

        /// <summary>HdrColor 用途だけ: 露出の範囲（EV、昇順、1 EV ごと）。それ以外は null。</summary>
        public int[] Exposures { get; }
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
                else if (reference.Usage == TextureUsage.HdrColor)
                {
                    if (!candidateMip.IsHdr)
                    {
                        return CandidateMetrics.CreateFailed(candidate, payloadBytes, reference.Usage, Loc.Text("HDR の値に復号されていない", "Not decoded to HDR values"));
                    }

                    metrics.ColorMips.Add(EvaluateHdr(reference, referenceMip, candidateMip, mip));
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

        /// <summary>HDR の 1 mip: 露出ごとに 8 ビットの画像にして色の指標で測り、最悪値にまとめる。</summary>
        private static MipColorMetrics EvaluateHdr(PreparedReference reference, DecodedMip referenceMip, DecodedMip candidateMip, int mipLevel)
        {
            // 範囲の段が多いときは間引いて測り、一番悪かった露出の両隣がまだなら追加で測る（間引きで最悪の露出を外さないため）。
            List<int> measured = HdrExposure.SelectCoarse(reference.Exposures);
            List<MipColorMetrics> perExposure = new List<MipColorMetrics>(measured.Count + 2);
            foreach (int ev in measured)
            {
                perExposure.Add(EvaluateExposure(reference, referenceMip, candidateMip, mipLevel, ev));
            }

            int worstExposure = HdrExposure.Merge(perExposure, measured).WorstExposure;
            foreach (int ev in HdrExposure.GetNeighbors(reference.Exposures, worstExposure, measured))
            {
                measured.Add(ev);
                perExposure.Add(EvaluateExposure(reference, referenceMip, candidateMip, mipLevel, ev));
            }

            return HdrExposure.Merge(perExposure, measured);
        }

        private static MipColorMetrics EvaluateExposure(PreparedReference reference, DecodedMip referenceMip, DecodedMip candidateMip, int mipLevel, int ev)
        {
            PreparedColorImage exposedReference = PreparedColorImage.FromOpaque(HdrExposure.Apply(referenceMip, ev));
            PreparedColorImage exposedCandidate = PreparedColorImage.FromOpaque(HdrExposure.Apply(candidateMip, ev));
            return ColorMetrics.Evaluate(exposedReference, exposedCandidate, mipLevel, reference.Parameters);
        }
    }
}
