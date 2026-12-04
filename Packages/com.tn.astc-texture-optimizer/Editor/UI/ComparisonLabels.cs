using System.Collections.Generic;
using System.Linq;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>比較ペインの選択肢とラベル（仕様第9.2節(1)）。指標は解析結果から読むだけで、再計算しない。</summary>
    public static class ComparisonLabels
    {
        private const double BytesPerMiB = 1048576.0;

        /// <summary>
        /// 選択肢: 参照、現行、Best の 6 形式（解析は常に Best のため、Fast / Normal は出さない）。未評価の候補も表示できる。
        /// </summary>
        /// <param name="isHdrFormat">今の形式が ASTC HDR か（候補は同じ系統の 6 形式）。</param>
        public static List<PreviewTarget> GetTargets(bool isHdrFormat = false)
        {
            List<PreviewTarget> targets = new List<PreviewTarget>
            {
                new PreviewTarget(PreviewSource.Reference),
                new PreviewTarget(PreviewSource.Current),
            };
            foreach (CompressionCandidate candidate in CandidateSearch.GetCandidates(SearchMode.Best, isHdrFormat))
            {
                targets.Add(new PreviewTarget(PreviewSource.Candidate, candidate));
            }

            return targets;
        }

        /// <summary>選択肢の表示名（候補は判定も付ける）。</summary>
        public static string GetOptionName(PreviewTarget target, OptimizationResult result)
        {
            if (target.Source != PreviewSource.Candidate)
            {
                return target.Source == PreviewSource.Current
                    ? Loc.T($"現行（{result.CurrentFormat}）", $"Current ({result.CurrentFormat})")
                    : target.DisplayName;
            }

            string recommended = result.Recommended.HasValue && result.Recommended.Value.Equals(target.Candidate) ? Loc.T(" ★推奨", " ★Recommended") : string.Empty;
            return $"{target.DisplayName} [{DescribeOutcome(FindRecord(result, target.Candidate))}]{recommended}";
        }

        /// <summary>
        /// ペインのラベル: 名称（判定付き） / 寸法（Cube は 1 面の寸法と面の数） / 容量。使う人に見せる文なので、指標の値（SSIM・ΔE など）と mip 番号は書かない。
        /// </summary>
        public static string Describe(PreviewTarget target, PreviewImage image, OptimizationResult result, int mipLevel)
        {
            int width = AstcMemoryEstimator.GetMipWidth(result.Width, mipLevel);
            int height = AstcMemoryEstimator.GetMipHeight(result.Height, mipLevel);
            string payload = image != null ? $"{image.PayloadBytes / BytesPerMiB:0.###} MiB" : "-";
            string size = result.FaceCount > 1
                ? Loc.T($"{width}x{height} × {result.FaceCount} 面", $"{width}x{height} x {result.FaceCount} faces")
                : $"{width}x{height}";
            return $"{GetOptionName(target, result)} | {size} | {payload}";
        }

        /// <summary>用途の表示名（一覧と進捗に出す）。</summary>
        public static string GetUsageName(TextureUsage usage)
        {
            switch (usage)
            {
                case TextureUsage.Color:
                    return Loc.T("色", "Color");
                case TextureUsage.ColorWithAlpha:
                    return Loc.T("色（アルファ付き）", "Color (with alpha)");
                case TextureUsage.NormalMap:
                    return Loc.T("法線マップ", "Normal map");
                case TextureUsage.LinearData:
                    return Loc.T("データ（Linear）", "Data (Linear)");
                case TextureUsage.HdrColor:
                    return Loc.T("色（HDR）", "Color (HDR)");
                default:
                    return Loc.T("対象外", "Not applicable");
            }
        }

        /// <summary>局所劣化が最も大きいタイルの範囲（画像座標。左下が原点）。指標がなければ false。</summary>
        public static bool TryGetWorstTile(PreviewTarget target, OptimizationResult result, int mipLevel, out RectInt tile)
        {
            tile = default;
            CandidateMetrics candidate = GetMetrics(target, result);
            if (candidate == null || candidate.Status != CandidateEvaluationStatus.Evaluated)
            {
                return false;
            }

            if (candidate.Usage == TextureUsage.NormalMap)
            {
                MipNormalMetrics normal = mipLevel < candidate.NormalMips.Count ? candidate.NormalMips[mipLevel] : null;
                return TryCreateTile(normal?.TileSize ?? 0, normal?.WorstTileX ?? 0, normal?.WorstTileY ?? 0, out tile);
            }

            if (candidate.Usage == TextureUsage.LinearData)
            {
                MipChannelMetrics channels = mipLevel < candidate.ChannelMips.Count ? candidate.ChannelMips[mipLevel] : null;
                return TryCreateTile(channels?.TileSize ?? 0, channels?.WorstTileX ?? 0, channels?.WorstTileY ?? 0, out tile);
            }

            MipColorMetrics metrics = GetColorMetrics(candidate, mipLevel);
            return TryCreateTile(metrics?.TileSize ?? 0, metrics?.WorstTileX ?? 0, metrics?.WorstTileY ?? 0, out tile);
        }

        /// <summary>HDR の素材で、一番悪かった露出（EV）。指標がなければ false。</summary>
        public static bool TryGetWorstExposure(PreviewTarget target, OptimizationResult result, int mipLevel, out int exposure)
        {
            exposure = 0;
            CandidateMetrics candidate = GetMetrics(target, result);
            bool isEvaluated = candidate != null && candidate.Status == CandidateEvaluationStatus.Evaluated && candidate.Usage == TextureUsage.HdrColor;
            MipColorMetrics metrics = isEvaluated ? GetColorMetrics(candidate, mipLevel) : null;
            if (metrics == null)
            {
                return false;
            }

            exposure = metrics.WorstExposure;
            return true;
        }

        private static bool TryCreateTile(int tileSize, int x, int y, out RectInt tile)
        {
            tile = new RectInt(x, y, tileSize, tileSize);
            return tileSize > 0;
        }

        public static CandidateRecord FindRecord(OptimizationResult result, CompressionCandidate candidate)
        {
            return result.Candidates.FirstOrDefault(record => record.Candidate.Equals(candidate));
        }

        private static CandidateMetrics GetMetrics(PreviewTarget target, OptimizationResult result)
        {
            switch (target.Source)
            {
                case PreviewSource.Current:
                    return result.BaselineMetrics;
                case PreviewSource.Candidate:
                    return FindRecord(result, target.Candidate)?.Metrics;
                default:
                    return null;
            }
        }

        /// <summary>不透明は色指標、アルファ付きは最も悪い合成背景の色指標。</summary>
        private static MipColorMetrics GetColorMetrics(CandidateMetrics metrics, int mipLevel)
        {
            if (metrics == null || metrics.Status != CandidateEvaluationStatus.Evaluated)
            {
                return null;
            }

            if (metrics.Usage != TextureUsage.ColorWithAlpha)
            {
                return mipLevel < metrics.ColorMips.Count ? metrics.ColorMips[mipLevel] : null;
            }

            if (mipLevel >= metrics.AlphaMips.Count)
            {
                return null;
            }

            return metrics.AlphaMips[mipLevel].Composites
                .OrderByDescending(composite => composite.Color.MaxTileMeanDeltaE ?? composite.Color.MeanDeltaE)
                .Select(composite => composite.Color)
                .FirstOrDefault();
        }

        public static string DescribeOutcome(CandidateRecord record)
        {
            if (record == null)
            {
                return Loc.T("未評価", "Not evaluated");
            }

            switch (record.Outcome)
            {
                case CandidateOutcome.Passed:
                    return Loc.T("合格", "Passed");
                case CandidateOutcome.Rejected:
                    return Loc.T("不合格", "Rejected");
                case CandidateOutcome.Undeterminable:
                    return Loc.T("判定不能", "Undeterminable");
                case CandidateOutcome.Failed:
                    return Loc.T("失敗", "Failed");
                default:
                    return Loc.T("未評価", "Not evaluated");
            }
        }
    }
}
