using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AstcTextureOptimizer.Editor;
using UnityEditor;

namespace AstcOptimizerDev
{
    /// <summary>
    /// Phase 2 の検証: 人工画像と CC0 実画像を TextureAnalyzer で解析し、表の行・詳細テキスト・比較画像を出力する。
    /// 出力先は Library/ASTCTextureOptimizer/PoC/phase2/。元アセットは変更しない。
    /// </summary>
    public static class Phase2AnalysisRunner
    {
        public const string RealTextureFolder = "Assets/AstcOptimizerDev/RealTextures";
        public const string OutputFolder = "Library/ASTCTextureOptimizer/PoC/phase2";

        public static List<string> GetAllTargets()
        {
            List<string> targets = new List<string>(TestTextureGenerator.GetAllAssetPaths());
            List<string> real = AssetDatabase.FindAssets("t:Texture2D", new[] { RealTextureFolder })
                .Select(AssetDatabase.GUIDToAssetPath)
                .OrderBy(path => path, StringComparer.Ordinal)
                .ToList();
            targets.AddRange(real);
            return targets;
        }

        /// <summary>検証素材 RealAlpha_* に Alpha Is Transparency を設定する（未設定のものだけ）。</summary>
        public static string ConfigureRealTextures()
        {
            List<string> changed = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets("t:Texture2D", new[] { RealTextureFolder }))
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                bool isAlphaTexture = Path.GetFileName(path).StartsWith("RealAlpha_", StringComparison.Ordinal);
                TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(path);
                if (isAlphaTexture && !importer.alphaIsTransparency)
                {
                    importer.alphaIsTransparency = true;
                    importer.SaveAndReimport();
                    changed.Add(path);
                }
            }

            return changed.Count == 0 ? "変更なし" : string.Join("\n", changed);
        }

        public static string TableHeader()
        {
            return "| 画像 | モード | 用途 | 判定 | 現行 | 推奨（括弧は参考） | 削減 | 現行 mip0 | 推奨 mip0 | 評価数 | 秒 | 理由 |\n"
                + "|---|---|---|---|---|---|---|---|---|---|---|---|";
        }

        /// <summary>1 枚を解析して表の 1 行を返す。詳細は {name}_{mode}.txt、Best のときは比較画像も出力する。</summary>
        public static string Run(string assetPath, SearchMode mode)
        {
            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            TextureAnalysisSettings settings = new TextureAnalysisSettings();
            settings.Search.Mode = mode;
            OptimizationResult result = TextureAnalyzer.Analyze(guid, settings, CancellationToken.None);

            string name = Path.GetFileNameWithoutExtension(assetPath);
            Directory.CreateDirectory(OutputFolder);
            File.WriteAllText($"{OutputFolder}/{name}_{mode}.txt", Phase2ResultFormatter.Describe(result), new UTF8Encoding(false));

            CompressionCandidate? shown = result.Recommended ?? result.ReferenceRecommendation;
            if (shown.HasValue && mode == SearchMode.Best)
            {
                ExportComparison(guid, shown.Value, result, $"{OutputFolder}/{name}_compare.png");
            }

            return Phase2ResultFormatter.ToTableRow(name, mode, result);
        }

        private static void ExportComparison(string guid, CompressionCandidate candidate, OptimizationResult result, string outputPath)
        {
            MipColorMetrics worst = Phase2ResultFormatter.GetMip0Color(result.Candidates.FirstOrDefault(r => r.Candidate.Equals(candidate) && r.Metrics != null)?.Metrics);
            int centerX = worst != null && worst.TileSize > 0 ? worst.WorstTileX + (worst.TileSize / 2) : result.Width / 2;
            int centerY = worst != null && worst.TileSize > 0 ? worst.WorstTileY + (worst.TileSize / 2) : result.Height / 2;
            ComparisonImageExporter.Export(guid, candidate, centerX, centerY, result.Usage == TextureUsage.ColorWithAlpha, outputPath);
        }
    }

    /// <summary>Phase 2 の結果を表・テキストに整形する。</summary>
    public static class Phase2ResultFormatter
    {
        public static string ToTableRow(string name, SearchMode mode, OptimizationResult result)
        {
            CompressionCandidate? shown = result.Recommended ?? result.ReferenceRecommendation;
            CandidateRecord shownRecord = shown.HasValue ? result.Candidates.FirstOrDefault(r => r.Candidate.Equals(shown.Value) && r.Metrics != null) : null;
            string recommended = !shown.HasValue ? "-" : result.Recommended.HasValue ? shown.Value.Name : $"({shown.Value.Name})";
            string saved = "-";
            if (shownRecord != null && result.CurrentBytes > 0)
            {
                saved = $"{(result.CurrentBytes - shownRecord.PayloadBytes) * 100.0 / result.CurrentBytes:F1}%";
            }

            string current = result.CurrentFormat != null ? $"{result.CurrentFormat}/{result.CurrentQuality}" : "-";
            int evaluated = result.Candidates.Count(r => r.Metrics != null);
            return $"| {name} | {mode} | {result.Usage} | {result.Status} | {current} | {recommended} | {saved} | {Summary(result.BaselineMetrics)} | {Summary(shownRecord?.Metrics)} | {evaluated} | {result.ElapsedSeconds:F1} | {result.Reason} |";
        }

        /// <summary>不透明は mip 0 の色指標、アルファ付きは最も悪い合成背景の色指標。</summary>
        public static MipColorMetrics GetMip0Color(CandidateMetrics metrics)
        {
            if (metrics == null || metrics.Status != CandidateEvaluationStatus.Evaluated)
            {
                return null;
            }

            if (metrics.Usage != TextureUsage.ColorWithAlpha)
            {
                return metrics.ColorMips.FirstOrDefault();
            }

            MipAlphaMetrics mip0 = metrics.AlphaMips.FirstOrDefault();
            return mip0?.Composites.OrderByDescending(c => c.Color.MaxTileMeanDeltaE ?? c.Color.MeanDeltaE).FirstOrDefault()?.Color;
        }

        private static string Summary(CandidateMetrics metrics)
        {
            MipColorMetrics color = GetMip0Color(metrics);
            if (color == null)
            {
                return "-";
            }

            string text = $"SSIM {F(color.Ssim)} ΔE {F(color.MeanDeltaE)}/p99 {F(color.P99DeltaE)} タイル {F(color.MinTileSsim)}";
            if (metrics.Usage == TextureUsage.ColorWithAlpha)
            {
                text = $"αMAE {F(metrics.AlphaMips[0].AlphaMae)} " + text;
            }

            return text;
        }

        public static string Describe(OptimizationResult result)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine($"{result.AssetPath} ({result.Guid})");
            builder.AppendLine($"用途: {result.Usage} / 判定: {result.Status} / 理由: {result.Reason}");
            builder.AppendLine($"寸法: {result.Width}x{result.Height} mip {result.MipCount} / 現行: {result.CurrentFormat}/{result.CurrentQuality} {result.CurrentBytes} bytes / 所要 {result.ElapsedSeconds:F1} 秒 / 候補インポート {result.CandidateImportCount} 回");
            builder.AppendLine($"推奨: {Name(result.Recommended)} / 参考推奨: {Name(result.ReferenceRecommendation)} / 削減: {result.SavedBytes} bytes ({result.SavedPercent:F1}%)");
            foreach (string warning in result.Warnings)
            {
                builder.AppendLine("警告: " + warning);
            }

            builder.AppendLine("[現行]");
            AppendMetrics(builder, result.BaselineMetrics);
            foreach (CandidateRecord record in result.Candidates)
            {
                builder.AppendLine($"[{record.Candidate.Name}] {record.PayloadBytes} bytes: {record.Outcome} {string.Join(" / ", record.Reasons)}");
                AppendMetrics(builder, record.Metrics);
            }

            return builder.ToString();
        }

        private static void AppendMetrics(StringBuilder builder, CandidateMetrics metrics)
        {
            if (metrics == null || metrics.Status != CandidateEvaluationStatus.Evaluated)
            {
                return;
            }

            foreach (MipColorMetrics mip in metrics.ColorMips)
            {
                builder.AppendLine("  " + DescribeColor($"mip{mip.MipLevel}", mip));
            }

            foreach (MipAlphaMetrics mip in metrics.AlphaMips)
            {
                string cutoffs = string.Join(", ", mip.Cutoffs.Select(c => $"cutoff {F(c.Cutoff)}: 不一致 {F(c.MismatchRate * 100)}% 面積差 {F(c.AreaDifferencePp)}pp"));
                builder.AppendLine($"  mip{mip.MipLevel} {mip.Width}x{mip.Height}: αMAE {F(mip.AlphaMae)} p99 {F(mip.AlphaP99)} 最大 {F(mip.AlphaMax)} タイル最大 {F(mip.MaxTileAlphaMae)} [{cutoffs}]");
                foreach (CompositeMetrics composite in mip.Composites)
                {
                    builder.AppendLine("    " + DescribeColor("合成 " + composite.Background, composite.Color));
                }
            }
        }

        private static string DescribeColor(string label, MipColorMetrics mip)
        {
            string psnr = mip.IsExactMatch ? "inf" : F(mip.Psnr);
            return $"{label} {mip.Width}x{mip.Height}: SSIM {F(mip.Ssim)}(w{mip.SsimWindow}) ΔE 平均 {F(mip.MeanDeltaE)} p95 {F(mip.P95DeltaE)} p99 {F(mip.P99DeltaE)} 最大 {F(mip.MaxDeltaE)} PSNR {psnr} タイル{mip.TileSize} SSIM最小 {F(mip.MinTileSsim)} ΔE最大 {F(mip.MaxTileMeanDeltaE)} 高エッジ {mip.HighEdgeTileCount}";
        }

        private static string Name(CompressionCandidate? candidate)
        {
            return candidate.HasValue ? candidate.Value.Name : "-";
        }

        private static string F(double? value)
        {
            return value.HasValue ? value.Value.ToString("0.####", CultureInfo.InvariantCulture) : "-";
        }
    }
}
