using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Threading;
using AstcTextureOptimizer.Editor;
using UnityEditor;
using UnityEngine;

namespace AstcOptimizerDev
{
    /// <summary>
    /// 指標の計算を変えたときに、値がビット単位で同じかを確かめる（開発用。パッケージには入れない）。
    /// 検証用の実画像を、キャッシュなし・全 6 形式を評価する設定で解析し、今の設定と全候補の指標の全項目を、
    /// キャッシュと同じ変換（double を丸めない）で 1 つのファイルに書き出す。
    /// </summary>
    public static class MetricsBaselineRunner
    {
        public const string OutputFolder = "Library/ASTCTextureOptimizer/PoC/metrics";

        /// <summary>指標を書き出す。戻り値は、枚数・行数・時間。</summary>
        public static string Write(string name, int textureLimit)
        {
            return WriteCore(name, textureLimit, false, false);
        }

        /// <summary>
        /// 作業領域を使い回して（解析のジョブと同じ）指標を書き出す。isReversed なら素材を逆の順で解析する
        /// （書き出す順は同じなので、<see cref="Compare"/> でそのまま比べられる）。
        /// </summary>
        public static string WriteShared(string name, int textureLimit, bool isReversed)
        {
            return WriteCore(name, textureLimit, true, isReversed);
        }

        private static string WriteCore(string name, int textureLimit, bool isShared, bool isReversed)
        {
            List<string> guids = AssetDatabase.FindAssets("t:Texture2D", new[] { BatchImportPocRunner.SourceFolder })
                .OrderBy(guid => AssetDatabase.GUIDToAssetPath(guid), StringComparer.Ordinal)
                .ToList();
            if (textureLimit > 0)
            {
                guids = guids.Take(textureLimit).ToList();
            }

            StringBuilder builder = new StringBuilder();
            int lineCount = 0;
            Stopwatch total = Stopwatch.StartNew();
            Dictionary<string, OptimizationResult> results = new Dictionary<string, OptimizationResult>();
            using (ReusableTextureWorkspace workspace = new ReusableTextureWorkspace())
            {
                foreach (string guid in isReversed ? Enumerable.Reverse(guids) : guids)
                {
                    TextureAnalysisSettings settings = new TextureAnalysisSettings { Workspace = isShared ? workspace : null };
                    settings.Search.CompareAll = true;
                    results[guid] = TextureAnalyzer.Analyze(guid, settings, CancellationToken.None);
                }
            }

            total.Stop();
            foreach (string guid in guids)
            {
                OptimizationResult result = results[guid];
                string asset = Path.GetFileName(result.AssetPath);
                builder.Append(asset).Append("\tusage\t").Append(result.Usage).Append('\t').Append(result.Status).Append('\n');
                lineCount++;
                if (result.BaselineMetrics != null)
                {
                    AppendMetrics(builder, asset, "Current", result.BaselineMetrics);
                    lineCount++;
                }

                foreach (CandidateRecord record in result.Candidates)
                {
                    if (record.Metrics != null)
                    {
                        AppendMetrics(builder, asset, record.Candidate.Name, record.Metrics);
                        lineCount++;
                    }
                }
            }

            Directory.CreateDirectory(OutputFolder);
            File.WriteAllText(Path.Combine(OutputFolder, name + ".tsv"), builder.ToString());
            return $"metrics name={name} shared={isShared} reversed={isReversed} textures={guids.Count} lines={lineCount} total={total.Elapsed.TotalSeconds:F1}s";
        }

        /// <summary>通常の探索（キャッシュなし）で全部の素材を解析する時間。isShared なら作業領域を使い回す（解析のジョブと同じ）。</summary>
        public static string TimeAnalysis(bool isShared)
        {
            List<string> guids = AssetDatabase.FindAssets("t:Texture2D", new[] { BatchImportPocRunner.SourceFolder })
                .OrderBy(guid => AssetDatabase.GUIDToAssetPath(guid), StringComparer.Ordinal)
                .ToList();
            int importCount = 0;
            Stopwatch total = Stopwatch.StartNew();
            using (ReusableTextureWorkspace workspace = new ReusableTextureWorkspace())
            {
                foreach (string guid in guids)
                {
                    TextureAnalysisSettings settings = new TextureAnalysisSettings { Workspace = isShared ? workspace : null };
                    importCount += TextureAnalyzer.Analyze(guid, settings, CancellationToken.None).Counters.ImportCount;
                }
            }

            return $"time shared={isShared} textures={guids.Count} imports={importCount} total={total.Elapsed.TotalSeconds:F1}s";
        }

        /// <summary>
        /// 指標を書き出しながら、目印ごとの合計時間（秒）と、GC の回数を測る。用途で絞るときは usageFilter に名前を入れる。
        /// </summary>
        public static string Profile(string name, int textureLimit, bool isShared = false)
        {
            List<Unity.Profiling.ProfilerRecorder> recorders = new List<Unity.Profiling.ProfilerRecorder>();
            foreach (string marker in MetricsProfiling.Names)
            {
                recorders.Add(Unity.Profiling.ProfilerRecorder.StartNew(
                    Unity.Profiling.ProfilerCategory.Scripts,
                    MetricsProfiling.Prefix + marker,
                    1,
                    Unity.Profiling.ProfilerRecorderOptions.SumAllSamplesInFrame | Unity.Profiling.ProfilerRecorderOptions.StartImmediately));
            }

            int gcBefore = GC.CollectionCount(0);
            string summary = WriteCore(name, textureLimit, isShared, false);
            int gcCount = GC.CollectionCount(0) - gcBefore;
            StringBuilder builder = new StringBuilder(summary);
            builder.Append($" gc={gcCount} |");
            for (int i = 0; i < recorders.Count; i++)
            {
                builder.Append($" {MetricsProfiling.Names[i]}={recorders[i].CurrentValue / 1e9:F2}");
                recorders[i].Dispose();
            }

            return builder.ToString();
        }

        /// <summary>
        /// 1 枚の素材について、今の設定でのインポートと全 mip の復号を繰り返し、生データと復号結果のハッシュが
        /// 何通り出たかを数える（すべて 1 なら毎回同じ）。1 回のインポートにつき decodesPerImport 回復号する。
        /// </summary>
        public static string StressDecode(string assetName, int importCount, int decodesPerImport)
        {
            string guid = AssetDatabase.FindAssets("t:Texture2D", new[] { BatchImportPocRunner.SourceFolder })
                .First(candidate => AssetDatabase.GUIDToAssetPath(candidate).EndsWith("/" + assetName));
            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(guid);
            HashSet<string> rawHashes = new HashSet<string>();
            List<Dictionary<string, int>> mipHashes = new List<Dictionary<string, int>>();
            List<string> events = new List<string>();
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot) { IsRawHashEnabled = true };
                for (int import = 0; import < importCount; import++)
                {
                    ImportedTexture imported = backend.ImportCurrent();
                    rawHashes.Add(imported.RawSha256);
                    for (int repeat = 0; repeat < decodesPerImport; repeat++)
                    {
                        for (int mip = 0; mip < imported.MipCount; mip++)
                        {
                            if (mipHashes.Count <= mip)
                            {
                                mipHashes.Add(new Dictionary<string, int>());
                            }

                            DecodedMip decoded = TextureDecodeBackend.DecodeMipViaGpu(((Texture2D)imported.Texture), mip);
                            string hash;
                            using (System.Security.Cryptography.SHA256 sha = System.Security.Cryptography.SHA256.Create())
                            {
                                hash = UnityImporterBackend.ToHex(sha.ComputeHash(decoded.Rgba32)).Substring(0, 8);
                            }

                            mipHashes[mip].TryGetValue(hash, out int seen);
                            mipHashes[mip][hash] = seen + 1;
                            if (seen == 0 && mipHashes[mip].Count > 1)
                            {
                                events.Add($"import{import}/repeat{repeat}/mip{mip}");
                            }
                        }
                    }
                }
            }

            string perMip = string.Join(" ", mipHashes.Select((hashes, mip) => $"mip{mip}:{string.Join("/", hashes.Values)}"));
            return $"stress asset={assetName} imports={importCount} decodesPerImport={decodesPerImport} rawHashes={rawHashes.Count} | {perMip} | firstSeen={string.Join(",", events.Take(8))}";
        }

        /// <summary>
        /// 1 枚の素材の解析（キャッシュなし、通常の探索）を繰り返し、今の設定と各候補の指標が何通り出たかを数える。
        /// すべて 1 通りなら、毎回同じ値が出ている。
        /// </summary>
        public static string RepeatAnalyze(string assetName, int count)
        {
            string guid = AssetDatabase.FindAssets("t:Texture2D", new[] { BatchImportPocRunner.SourceFolder })
                .First(candidate => AssetDatabase.GUIDToAssetPath(candidate).EndsWith("/" + assetName));
            Dictionary<string, Dictionary<string, int>> seen = new Dictionary<string, Dictionary<string, int>>();
            List<string> events = new List<string>();
            for (int i = 0; i < count; i++)
            {
                OptimizationResult result = TextureAnalyzer.Analyze(guid, new TextureAnalysisSettings(), CancellationToken.None);
                List<(string label, CandidateMetrics metrics)> items = new List<(string, CandidateMetrics)>();
                if (result.BaselineMetrics != null)
                {
                    items.Add(("Current", result.BaselineMetrics));
                }

                items.AddRange(result.Candidates.Where(record => record.Metrics != null).Select(record => (record.Candidate.Name, record.Metrics)));
                foreach ((string label, CandidateMetrics metrics) in items)
                {
                    string json = JsonUtility.ToJson(CacheConverter.ToCache(metrics));
                    if (!seen.TryGetValue(label, out Dictionary<string, int> variants))
                    {
                        variants = new Dictionary<string, int>();
                        seen[label] = variants;
                    }

                    variants.TryGetValue(json, out int times);
                    variants[json] = times + 1;
                    if (times == 0 && variants.Count > 1)
                    {
                        events.Add($"run{i}/{label}");
                    }
                }
            }

            string summary = string.Join(" ", seen.Select(pair => $"{pair.Key}:{string.Join("/", pair.Value.Values)}"));
            return $"repeat asset={assetName} runs={count} | {summary} | firstSeen={string.Join(",", events.Take(8))}";
        }

        /// <summary>2 つの書き出しを、行ごとに完全に比べる。</summary>
        public static string Compare(string baseName, string otherName)
        {
            string[] left = File.ReadAllLines(Path.Combine(OutputFolder, baseName + ".tsv"));
            string[] right = File.ReadAllLines(Path.Combine(OutputFolder, otherName + ".tsv"));
            List<string> differences = new List<string>();
            int count = Math.Max(left.Length, right.Length);
            for (int i = 0; i < count; i++)
            {
                string a = i < left.Length ? left[i] : null;
                string b = i < right.Length ? right[i] : null;
                if (a != b)
                {
                    string[] parts = (a ?? b).Split('\t');
                    differences.Add($"{parts[0]}/{parts[1]}");
                }
            }

            return $"compare {baseName}={left.Length} {otherName}={right.Length} different={differences.Count} {string.Join(", ", differences.Take(6))}";
        }

        private static void AppendMetrics(StringBuilder builder, string asset, string label, CandidateMetrics metrics)
        {
            string json = JsonUtility.ToJson(CacheConverter.ToCache(metrics));
            builder.Append(asset).Append('\t').Append(label).Append('\t').Append(metrics.Status).Append('\t').Append(json).Append('\n');
        }
    }
}
