using System;
using System.Collections.Generic;
using System.Linq;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>測定値（CandidateMetrics）とキャッシュのデータ（CacheCandidate）の相互変換。評価に成功した候補だけを保存する。</summary>
    public static class CacheConverter
    {
        public static CacheCandidate ToCache(CandidateMetrics metrics)
        {
            if (metrics.Status != CandidateEvaluationStatus.Evaluated)
            {
                throw new ArgumentException(Loc.T("評価に失敗した候補は保存しない。", "Candidates whose evaluation failed are not saved."), nameof(metrics));
            }

            CacheCandidate entry = new CacheCandidate
            {
                format = metrics.Candidate.Format.Name,
                quality = (int)metrics.Candidate.Quality,
                payloadBytes = metrics.PayloadBytes,
                usage = metrics.Usage.ToString(),
            };
            entry.colorMips.AddRange(metrics.ColorMips.Select(ToCache));
            entry.alphaMips.AddRange(metrics.AlphaMips.Select(ToCache));
            entry.normalMips.AddRange(metrics.NormalMips.Select(ToCache));
            entry.channelMips.AddRange(metrics.ChannelMips.Select(ToCache));
            return entry;
        }

        /// <summary>保存済みの候補を測定値に戻す。形式や用途を解釈できなければ false（その候補は未評価として扱う）。</summary>
        public static bool TryFromCache(CacheCandidate entry, out CandidateMetrics metrics)
        {
            metrics = null;
            if (!TryParseFormat(entry.format, out AstcBlockFormat format) || !Enum.TryParse(entry.usage, out TextureUsage usage))
            {
                return false;
            }

            metrics = new CandidateMetrics
            {
                Candidate = new CompressionCandidate(format, (CompressorQuality)entry.quality),
                PayloadBytes = entry.payloadBytes,
                Status = CandidateEvaluationStatus.Evaluated,
                Usage = usage,
            };
            metrics.ColorMips.AddRange(entry.colorMips.Select(FromCache));
            metrics.AlphaMips.AddRange(entry.alphaMips.Select(FromCache));
            metrics.NormalMips.AddRange((entry.normalMips ?? new List<CacheNormalMip>()).Select(FromCache));
            metrics.ChannelMips.AddRange((entry.channelMips ?? new List<CacheChannelMip>()).Select(FromCache));
            return true;
        }

        public static bool TryParseFormat(string name, out AstcBlockFormat format)
        {
            foreach (AstcBlockFormat candidate in AstcBlockFormat.All)
            {
                if (candidate.Name == name)
                {
                    format = candidate;
                    return true;
                }
            }

            format = default;
            return false;
        }

        private static CacheColorMip ToCache(MipColorMetrics m)
        {
            return new CacheColorMip
            {
                mipLevel = m.MipLevel, width = m.Width, height = m.Height,
                meanDeltaE = m.MeanDeltaE, p95DeltaE = m.P95DeltaE, p99DeltaE = m.P99DeltaE, maxDeltaE = m.MaxDeltaE,
                isExactMatch = m.IsExactMatch, psnr = m.IsExactMatch ? 0 : m.Psnr,
                hasSsim = m.Ssim.HasValue, ssim = m.Ssim ?? 0, ssimWindow = m.SsimWindow,
                tileSize = m.TileSize,
                hasMinTileSsim = m.MinTileSsim.HasValue, minTileSsim = m.MinTileSsim ?? 0,
                hasMaxTileMeanDeltaE = m.MaxTileMeanDeltaE.HasValue, maxTileMeanDeltaE = m.MaxTileMeanDeltaE ?? 0,
                worstTileX = m.WorstTileX, worstTileY = m.WorstTileY,
                highEdgeTileCount = m.HighEdgeTileCount,
                hasHighEdgeMinTileSsim = m.HighEdgeMinTileSsim.HasValue, highEdgeMinTileSsim = m.HighEdgeMinTileSsim ?? 0,
                hasHighEdgeMaxTileMeanDeltaE = m.HighEdgeMaxTileMeanDeltaE.HasValue, highEdgeMaxTileMeanDeltaE = m.HighEdgeMaxTileMeanDeltaE ?? 0,
            };
        }

        private static MipColorMetrics FromCache(CacheColorMip c)
        {
            return new MipColorMetrics
            {
                MipLevel = c.mipLevel, Width = c.width, Height = c.height,
                MeanDeltaE = c.meanDeltaE, P95DeltaE = c.p95DeltaE, P99DeltaE = c.p99DeltaE, MaxDeltaE = c.maxDeltaE,
                IsExactMatch = c.isExactMatch, Psnr = c.psnr,
                Ssim = c.hasSsim ? c.ssim : (double?)null, SsimWindow = c.ssimWindow,
                TileSize = c.tileSize,
                MinTileSsim = c.hasMinTileSsim ? c.minTileSsim : (double?)null,
                MaxTileMeanDeltaE = c.hasMaxTileMeanDeltaE ? c.maxTileMeanDeltaE : (double?)null,
                WorstTileX = c.worstTileX, WorstTileY = c.worstTileY,
                HighEdgeTileCount = c.highEdgeTileCount,
                HighEdgeMinTileSsim = c.hasHighEdgeMinTileSsim ? c.highEdgeMinTileSsim : (double?)null,
                HighEdgeMaxTileMeanDeltaE = c.hasHighEdgeMaxTileMeanDeltaE ? c.highEdgeMaxTileMeanDeltaE : (double?)null,
            };
        }

        private static CacheAlphaMip ToCache(MipAlphaMetrics m)
        {
            CacheAlphaMip entry = new CacheAlphaMip
            {
                mipLevel = m.MipLevel, width = m.Width, height = m.Height,
                alphaMae = m.AlphaMae, alphaP95 = m.AlphaP95, alphaP99 = m.AlphaP99, alphaMax = m.AlphaMax,
                hasMaxTileAlphaMae = m.MaxTileAlphaMae.HasValue, maxTileAlphaMae = m.MaxTileAlphaMae ?? 0,
            };
            entry.cutoffs.AddRange(m.Cutoffs.Select(c => new CacheCutoff
            {
                cutoff = c.Cutoff, mismatchRate = c.MismatchRate, areaDifferencePp = c.AreaDifferencePp, referenceOpaqueRate = c.ReferenceOpaqueRate,
            }));
            entry.composites.AddRange(m.Composites.Select(c => new CacheComposite { background = c.Background, color = ToCache(c.Color) }));
            return entry;
        }

        private static CacheNormalMip ToCache(MipNormalMetrics m)
        {
            return new CacheNormalMip
            {
                mipLevel = m.MipLevel, width = m.Width, height = m.Height,
                meanAngle = m.MeanAngle, p95Angle = m.P95Angle, p99Angle = m.P99Angle, maxAngle = m.MaxAngle,
                invalidPixelCount = m.InvalidPixelCount, tileSize = m.TileSize,
                hasMaxTileMeanAngle = m.MaxTileMeanAngle.HasValue, maxTileMeanAngle = m.MaxTileMeanAngle ?? 0,
                worstTileX = m.WorstTileX, worstTileY = m.WorstTileY,
            };
        }

        private static MipNormalMetrics FromCache(CacheNormalMip c)
        {
            return new MipNormalMetrics
            {
                MipLevel = c.mipLevel, Width = c.width, Height = c.height,
                MeanAngle = c.meanAngle, P95Angle = c.p95Angle, P99Angle = c.p99Angle, MaxAngle = c.maxAngle,
                InvalidPixelCount = c.invalidPixelCount, TileSize = c.tileSize,
                MaxTileMeanAngle = c.hasMaxTileMeanAngle ? c.maxTileMeanAngle : (double?)null,
                WorstTileX = c.worstTileX, WorstTileY = c.worstTileY,
            };
        }

        private static CacheChannelMip ToCache(MipChannelMetrics m)
        {
            CacheChannelMip entry = new CacheChannelMip
            {
                mipLevel = m.MipLevel, width = m.Width, height = m.Height,
                tileSize = m.TileSize, worstTileX = m.WorstTileX, worstTileY = m.WorstTileY,
            };
            entry.channels.AddRange(m.Channels.Select(c => new CacheChannel
            {
                channel = c.Channel, mae = c.Mae, p95 = c.P95, p99 = c.P99, max = c.Max,
                hasMaxTileMae = c.MaxTileMae.HasValue, maxTileMae = c.MaxTileMae ?? 0,
                isBinary = c.IsBinary, mismatchRate = c.MismatchRate,
            }));
            return entry;
        }

        private static MipChannelMetrics FromCache(CacheChannelMip c)
        {
            MipChannelMetrics metrics = new MipChannelMetrics
            {
                MipLevel = c.mipLevel, Width = c.width, Height = c.height,
                TileSize = c.tileSize, WorstTileX = c.worstTileX, WorstTileY = c.worstTileY,
            };
            metrics.Channels.AddRange((c.channels ?? new List<CacheChannel>()).Select(x => new ChannelErrorMetrics
            {
                Channel = x.channel, Mae = x.mae, P95 = x.p95, P99 = x.p99, Max = x.max,
                MaxTileMae = x.hasMaxTileMae ? x.maxTileMae : (double?)null,
                IsBinary = x.isBinary, MismatchRate = x.mismatchRate,
            }));
            return metrics;
        }

        private static MipAlphaMetrics FromCache(CacheAlphaMip c)
        {
            MipAlphaMetrics metrics = new MipAlphaMetrics
            {
                MipLevel = c.mipLevel, Width = c.width, Height = c.height,
                AlphaMae = c.alphaMae, AlphaP95 = c.alphaP95, AlphaP99 = c.alphaP99, AlphaMax = c.alphaMax,
                MaxTileAlphaMae = c.hasMaxTileAlphaMae ? c.maxTileAlphaMae : (double?)null,
            };
            metrics.Cutoffs.AddRange(c.cutoffs.Select(x => new CutoffMetrics
            {
                Cutoff = x.cutoff, MismatchRate = x.mismatchRate, AreaDifferencePp = x.areaDifferencePp, ReferenceOpaqueRate = x.referenceOpaqueRate,
            }));
            metrics.Composites.AddRange(c.composites.Select(x => new CompositeMetrics { Background = x.background, Color = FromCache(x.color) }));
            return metrics;
        }
    }
}
