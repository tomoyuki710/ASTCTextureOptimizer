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
        public static List<PreviewTarget> GetTargets()
        {
            List<PreviewTarget> targets = new List<PreviewTarget>
            {
                new PreviewTarget(PreviewSource.Reference),
                new PreviewTarget(PreviewSource.Current),
            };
            foreach (CompressionCandidate candidate in CandidateSearch.GetCandidates(SearchMode.Best))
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
                return target.Source == PreviewSource.Current ? $"現行（{result.CurrentFormat}）" : target.DisplayName;
            }

            string recommended = result.Recommended.HasValue && result.Recommended.Value.Equals(target.Candidate) ? " ★推奨" : string.Empty;
            return $"{target.DisplayName} [{DescribeOutcome(FindRecord(result, target.Candidate))}]{recommended}";
        }

        /// <summary>
        /// ペインのラベル: 名称（判定付き） / 寸法 / 容量。使う人に見せる文なので、指標の値（SSIM・ΔE など）と mip 番号は書かない。
        /// </summary>
        public static string Describe(PreviewTarget target, PreviewImage image, OptimizationResult result, int mipLevel)
        {
            int width = AstcMemoryEstimator.GetMipWidth(result.Width, mipLevel);
            int height = AstcMemoryEstimator.GetMipHeight(result.Height, mipLevel);
            string payload = image != null ? $"{image.PayloadBytes / BytesPerMiB:0.###} MiB" : "-";
            return $"{GetOptionName(target, result)} | {width}x{height} | {payload}";
        }

        /// <summary>局所劣化が最も大きいタイルの範囲（画像座標。左下が原点）。指標がなければ false。</summary>
        public static bool TryGetWorstTile(PreviewTarget target, OptimizationResult result, int mipLevel, out RectInt tile)
        {
            MipColorMetrics metrics = GetColorMetrics(GetMetrics(target, result), mipLevel);
            if (metrics == null || metrics.TileSize == 0)
            {
                tile = default;
                return false;
            }

            tile = new RectInt(metrics.WorstTileX, metrics.WorstTileY, metrics.TileSize, metrics.TileSize);
            return true;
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

        private static string DescribeOutcome(CandidateRecord record)
        {
            if (record == null)
            {
                return "未評価";
            }

            switch (record.Outcome)
            {
                case CandidateOutcome.Passed:
                    return "合格";
                case CandidateOutcome.Rejected:
                    return "不合格";
                case CandidateOutcome.Undeterminable:
                    return "判定不能";
                case CandidateOutcome.Failed:
                    return "失敗";
                default:
                    return "未評価";
            }
        }
    }
}
