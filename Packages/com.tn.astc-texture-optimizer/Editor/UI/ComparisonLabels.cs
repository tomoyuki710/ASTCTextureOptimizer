using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>比較ペインの選択肢とラベル（仕様第9.2節(1)）。指標は解析結果から読むだけで、再計算しない。</summary>
    public static class ComparisonLabels
    {
        private const double BytesPerMiB = 1048576.0;

        /// <summary>選択肢: 参照、現行、全候補（6 形式 x 3 Quality）。未評価の候補も表示できる（指標は未評価と表示）。</summary>
        public static List<PreviewTarget> GetTargets()
        {
            List<PreviewTarget> targets = new List<PreviewTarget>
            {
                new PreviewTarget(PreviewSource.Reference),
                new PreviewTarget(PreviewSource.Current),
            };
            foreach (CompressionCandidate candidate in CandidateSearch.GetCandidates(SearchMode.Exhaustive))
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
                return target.Source == PreviewSource.Current ? $"現行（{result.CurrentFormat}/{result.CurrentQuality}）" : target.Name;
            }

            string recommended = result.Recommended.HasValue && result.Recommended.Value.Equals(target.Candidate) ? " ★推奨" : string.Empty;
            return $"{target.Name} [{DescribeOutcome(FindRecord(result, target.Candidate))}]{recommended}";
        }

        /// <summary>ペインのラベル: 名称 / 形式 / 実効寸法 / mip / ペイロード / 指標 / 判定。</summary>
        public static string Describe(PreviewTarget target, PreviewImage image, OptimizationResult result, int mipLevel)
        {
            string format = image != null ? image.Format.ToString() : "未生成";
            int width = AstcMemoryEstimator.GetMipWidth(result.Width, mipLevel);
            int height = AstcMemoryEstimator.GetMipHeight(result.Height, mipLevel);
            string payload = image != null ? $"{image.PayloadBytes / BytesPerMiB:0.###} MiB" : "-";
            string metrics = target.Source == PreviewSource.Reference ? "指標: -（比較の基準）" : DescribeMetrics(GetMetrics(target, result), mipLevel);
            string outcome = target.Source == PreviewSource.Candidate ? DescribeOutcome(FindRecord(result, target.Candidate)) : (target.Source == PreviewSource.Current ? "現行" : "基準");
            return $"{GetOptionName(target, result)} | {format} | {width}x{height} (mip {mipLevel}/{result.MipCount - 1}) | {payload} | {metrics} | {outcome}";
        }

        /// <summary>局所劣化が最も大きいタイルの中心（画像座標）。指標がなければ false。</summary>
        public static bool TryGetWorstTileCenter(PreviewTarget target, OptimizationResult result, int mipLevel, out Vector2 center)
        {
            MipColorMetrics metrics = GetColorMetrics(GetMetrics(target, result), mipLevel);
            if (metrics == null || metrics.TileSize == 0)
            {
                center = default;
                return false;
            }

            center = new Vector2(metrics.WorstTileX + (metrics.TileSize / 2f), metrics.WorstTileY + (metrics.TileSize / 2f));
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

        private static string DescribeMetrics(CandidateMetrics metrics, int mipLevel)
        {
            MipColorMetrics color = GetColorMetrics(metrics, mipLevel);
            if (color == null)
            {
                return "指標: 未評価";
            }

            string text = $"SSIM {F(color.Ssim)} ΔE 平均 {F(color.MeanDeltaE)} p99 {F(color.P99DeltaE)} タイル SSIM {F(color.MinTileSsim)}";
            if (metrics.Usage == TextureUsage.ColorWithAlpha)
            {
                text = $"αMAE {F(metrics.AlphaMips[mipLevel].AlphaMae)} " + text;
            }

            return text;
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

        private static string F(double? value)
        {
            return value.HasValue ? value.Value.ToString("0.####", CultureInfo.InvariantCulture) : "-";
        }
    }
}
