using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using AstcTextureOptimizer.Editor;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace AstcOptimizerDev
{
    /// <summary>
    /// まとめてインポートする方式の PoC（開発用。パッケージには入れない）。
    /// 検証用の実画像について、参照（RGBA32）と ASTC の 6 形式（Best）をインポートし、時間と生データの SHA-256 を記録する。
    /// 元アセットは変更しない。並列インポートは、今の起動中だけの値（ActiveRefreshImportMode）で切り替え、測った後に元へ戻す。ProjectSettings は変えない。
    /// </summary>
    public static class BatchImportPocRunner
    {
        public const string SourceFolder = "Assets/AstcOptimizerDev/RealTextures";
        public const string OutputFolder = "Library/ASTCTextureOptimizer/PoC/batch";

        private sealed class Variant
        {
            public string Label;
            public CompressionCandidate? Candidate;
        }

        /// <summary>今の方式: コピー 1 つを使い回し、SaveAndReimport を 1 回ずつ呼ぶ。</summary>
        public static string RunSequential(string outputName, int textureLimit)
        {
            List<string> guids = FindSourceGuids(textureLimit);
            List<Variant> variants = CreateVariants();
            Dictionary<string, string> hashes = new Dictionary<string, string>();
            Stopwatch total = Stopwatch.StartNew();
            foreach (string guid in guids)
            {
                AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(guid);
                string name = Path.GetFileName(snapshot.AssetPath);
                using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
                {
                    UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot) { IsRawHashEnabled = true };
                    foreach (Variant variant in variants)
                    {
                        ImportedTexture imported = variant.Candidate.HasValue
                            ? backend.ImportCandidate(variant.Candidate.Value)
                            : backend.ImportReference();
                        hashes[$"{name}|{variant.Label}"] = $"{imported.Format}|{imported.RawSha256}";
                    }
                }
            }

            total.Stop();
            WriteHashes(outputName, hashes);
            return $"sequential textures={guids.Count} imports={hashes.Count} total={total.Elapsed.TotalSeconds:F1}s mode={AssetDatabase.ActiveRefreshImportMode}";
        }

        /// <summary>
        /// まとめる方式: 種類ごとに別のコピーを作り、設定を書いてから、まとめてインポートする。
        /// </summary>
        /// <param name="importMode">0 = 並列なし（InProcess）、1 = 並列あり（OutOfProcessPerQueue）。</param>
        /// <param name="workerCount">ワーカーの数。0 以下なら今の設定のまま。</param>
        /// <param name="texturesPerBatch">1 回にまとめる枚数。0 以下なら全部を 1 回で。</param>
        /// <param name="trigger">"refresh" = WriteImportSettingsIfDirty と Refresh、"save" = StartAssetEditing の中で SaveAndReimport。</param>
        public static string RunBatched(string outputName, int textureLimit, int importMode, int workerCount, int texturesPerBatch, string trigger)
        {
            List<string> guids = FindSourceGuids(textureLimit);
            List<Variant> variants = CreateVariants();
            Dictionary<string, string> hashes = new Dictionary<string, string>();
            AssetDatabase.RefreshImportMode previousMode = AssetDatabase.ActiveRefreshImportMode;
            int previousWorkers = AssetDatabase.DesiredWorkerCount;
            double copySeconds = 0;
            double firstImportSeconds = 0;
            double settingsSeconds = 0;
            double secondImportSeconds = 0;
            double readSeconds = 0;
            Stopwatch total = Stopwatch.StartNew();
            try
            {
                AssetDatabase.ActiveRefreshImportMode = (AssetDatabase.RefreshImportMode)importMode;
                if (workerCount > 0)
                {
                    AssetDatabase.DesiredWorkerCount = workerCount;
                }

                int batchSize = texturesPerBatch > 0 ? texturesPerBatch : guids.Count;
                for (int start = 0; start < guids.Count; start += batchSize)
                {
                    List<string> batch = guids.Skip(start).Take(batchSize).ToList();
                    using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
                    {
                        // 1. 画像のバイトだけをコピーする（.meta は作らない）。
                        Stopwatch step = Stopwatch.StartNew();
                        List<(AndroidImportSnapshot snapshot, Variant variant, string path)> copies = new List<(AndroidImportSnapshot, Variant, string)>();
                        int index = 0;
                        foreach (string guid in batch)
                        {
                            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(guid);
                            foreach (Variant variant in variants)
                            {
                                index++;
                                string path = $"{workspace.SessionFolder}/b{index}_{Path.GetFileName(snapshot.AssetPath)}";
                                File.Copy(ToFullPath(snapshot.AssetPath), ToFullPath(path), false);
                                copies.Add((snapshot, variant, path));
                            }
                        }

                        copySeconds += step.Elapsed.TotalSeconds;

                        // 2. 既定の設定でまとめてインポートする（Importer を作るため。結果は使わない）。
                        step.Restart();
                        AssetDatabase.Refresh();
                        firstImportSeconds += step.Elapsed.TotalSeconds;

                        // 3. 設定を書き、まとめてインポートする。
                        step.Restart();
                        AssetDatabase.StartAssetEditing();
                        try
                        {
                            foreach ((AndroidImportSnapshot snapshot, Variant variant, string path) in copies)
                            {
                                TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(path);
                                ApplySettings(importer, snapshot, variant);
                                if (trigger == "save")
                                {
                                    importer.SaveAndReimport();
                                }
                                else
                                {
                                    AssetDatabase.WriteImportSettingsIfDirty(path);
                                }
                            }

                            settingsSeconds += step.Elapsed.TotalSeconds;
                            step.Restart();
                        }
                        finally
                        {
                            AssetDatabase.StopAssetEditing();
                        }

                        AssetDatabase.Refresh();
                        secondImportSeconds += step.Elapsed.TotalSeconds;

                        // 4. 結果を読む。
                        step.Restart();
                        foreach ((AndroidImportSnapshot snapshot, Variant variant, string path) in copies)
                        {
                            Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                            string key = $"{Path.GetFileName(snapshot.AssetPath)}|{variant.Label}";
                            hashes[key] = texture == null ? "null" : $"{texture.format}|{ComputeRawSha256(texture)}";
                        }

                        readSeconds += step.Elapsed.TotalSeconds;
                    }
                }
            }
            finally
            {
                AssetDatabase.ActiveRefreshImportMode = previousMode;
                AssetDatabase.DesiredWorkerCount = previousWorkers;
            }

            total.Stop();
            WriteHashes(outputName, hashes);
            return $"batched textures={guids.Count} imports={hashes.Count} total={total.Elapsed.TotalSeconds:F1}s copy={copySeconds:F1}s firstImport={firstImportSeconds:F1}s settings={settingsSeconds:F1}s secondImport={secondImportSeconds:F1}s read={readSeconds:F1}s mode={(AssetDatabase.RefreshImportMode)importMode} workers={(workerCount > 0 ? workerCount : previousWorkers)} perBatch={texturesPerBatch} trigger={trigger} restoredMode={AssetDatabase.ActiveRefreshImportMode} restoredWorkers={AssetDatabase.DesiredWorkerCount} cores={SystemInfo.processorCount}";
        }

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern IntPtr GetShellWindow();

        [System.Runtime.InteropServices.DllImport("user32.dll")]
        private static extern bool SetForegroundWindow(IntPtr window);

        /// <summary>
        /// 今の方式を、Unity が前面のときと裏のときで測る。裏にするときは、デスクトップを前面にする。
        /// 測る前と後に、Unity が前面かどうかを記録する。
        /// </summary>
        public static string RunSequentialWithFocus(string outputName, int textureLimit, bool isBackground)
        {
            if (isBackground)
            {
                SetForegroundWindow(GetShellWindow());
            }

            bool wasActive = UnityEditorInternal.InternalEditorUtility.isApplicationActive;
            string result = RunSequential(outputName, textureLimit);
            bool isActive = UnityEditorInternal.InternalEditorUtility.isApplicationActive;
            return $"{result} requestedBackground={isBackground} activeBefore={wasActive} activeAfter={isActive}";
        }

        /// <summary>
        /// 解析の時間の内訳。キャッシュなしで実際に解析し、そのあと、同じ内容のインポートと復号だけを行って時間を測る。
        /// 「残り」（解析の全体からコピー・インポート・復号を引いたもの）が、指標の計算などの時間になる。
        /// </summary>
        public static string RunBreakdown(int textureLimit)
        {
            List<string> guids = FindSourceGuids(textureLimit);
            double analyzeSeconds = 0;
            double copySeconds = 0;
            double importSeconds = 0;
            double decodeSeconds = 0;
            int importCount = 0;
            int decodedMipCount = 0;
            int analyzerImportCount = 0;
            int metricsCount = 0;
            bool wasActive = UnityEditorInternal.InternalEditorUtility.isApplicationActive;
            foreach (string guid in guids)
            {
                Stopwatch step = Stopwatch.StartNew();
                OptimizationResult result = TextureAnalyzer.Analyze(guid, new TextureAnalysisSettings(), System.Threading.CancellationToken.None);
                analyzeSeconds += step.Elapsed.TotalSeconds;
                analyzerImportCount += result.Counters.ImportCount;
                metricsCount += result.Counters.MetricsEvaluationCount;
                List<CompressionCandidate> evaluated = result.Candidates
                    .Where(record => record.Metrics != null)
                    .Select(record => record.Candidate)
                    .ToList();

                AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(guid);
                using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
                {
                    step.Restart();
                    UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot);
                    copySeconds += step.Elapsed.TotalSeconds;

                    step.Restart();
                    ImportedTexture current = backend.ImportCurrent();
                    importSeconds += step.Elapsed.TotalSeconds;
                    importCount++;
                    step.Restart();
                    for (int mip = 0; mip < current.MipCount; mip++)
                    {
                        TextureDecodeBackend.DecodeMipViaGpu(((Texture2D)current.Texture), mip);
                        decodedMipCount++;
                    }

                    decodeSeconds += step.Elapsed.TotalSeconds;

                    step.Restart();
                    ImportedTexture reference = backend.ImportReference();
                    importSeconds += step.Elapsed.TotalSeconds;
                    importCount++;
                    step.Restart();
                    for (int mip = 0; mip < reference.MipCount; mip++)
                    {
                        TextureDecodeBackend.ReadUncompressedMip(((Texture2D)reference.Texture), mip);
                        decodedMipCount++;
                    }

                    decodeSeconds += step.Elapsed.TotalSeconds;

                    foreach (CompressionCandidate candidate in evaluated)
                    {
                        step.Restart();
                        ImportedTexture imported = backend.ImportCandidate(candidate);
                        importSeconds += step.Elapsed.TotalSeconds;
                        importCount++;
                        step.Restart();
                        for (int mip = 0; mip < imported.MipCount; mip++)
                        {
                            TextureDecodeBackend.DecodeMipViaGpu(((Texture2D)imported.Texture), mip);
                            decodedMipCount++;
                        }

                        decodeSeconds += step.Elapsed.TotalSeconds;
                    }
                }
            }

            bool isActive = UnityEditorInternal.InternalEditorUtility.isApplicationActive;
            double rest = analyzeSeconds - copySeconds - importSeconds - decodeSeconds;
            return $"breakdown textures={guids.Count} analyze={analyzeSeconds:F1}s analyzerImports={analyzerImportCount} metricsEvaluations={metricsCount} | replay: copy={copySeconds:F1}s import={importSeconds:F1}s({importCount}) decode={decodeSeconds:F1}s({decodedMipCount} mips) rest={rest:F1}s activeBefore={wasActive} activeAfter={isActive}";
        }

        /// <summary>2 つの記録を比べる。</summary>
        public static string Compare(string baseName, string otherName)
        {
            Dictionary<string, string> left = ReadHashes(baseName);
            Dictionary<string, string> right = ReadHashes(otherName);
            List<string> differences = new List<string>();
            foreach (KeyValuePair<string, string> pair in left)
            {
                bool isSame = right.TryGetValue(pair.Key, out string value) && value == pair.Value;
                if (!isSame)
                {
                    differences.Add(pair.Key);
                }
            }

            string sample = string.Join(", ", differences.Take(5));
            return $"compare {baseName}={left.Count} {otherName}={right.Count} different={differences.Count} {sample}";
        }

        private static void ApplySettings(TextureImporter importer, AndroidImportSnapshot snapshot, Variant variant)
        {
            // UnityImporterBackend.ApplySettings と同じ内容。
            importer.SetTextureSettings(snapshot.CopyTextureSettings());
            importer.SetPlatformTextureSettings(snapshot.CopyDefaultPlatformSettings());
            TextureImporterPlatformSettings android = snapshot.CreateAndroidOverrideBase();
            if (variant.Candidate.HasValue)
            {
                android.format = variant.Candidate.Value.Format.ImporterFormat;
                android.compressionQuality = (int)variant.Candidate.Value.Quality;
            }
            else
            {
                android.format = TextureImporterFormat.RGBA32;
            }

            importer.SetPlatformTextureSettings(android);
            importer.isReadable = true;
        }

        private static List<Variant> CreateVariants()
        {
            List<Variant> variants = new List<Variant> { new Variant { Label = "Reference" } };
            foreach (AstcBlockFormat format in AstcBlockFormat.All)
            {
                variants.Add(new Variant { Label = format.Name, Candidate = new CompressionCandidate(format, CompressorQuality.Best) });
            }

            return variants;
        }

        private static List<string> FindSourceGuids(int textureLimit)
        {
            List<string> guids = AssetDatabase.FindAssets("t:Texture2D", new[] { SourceFolder })
                .OrderBy(guid => AssetDatabase.GUIDToAssetPath(guid), StringComparer.Ordinal)
                .ToList();
            return textureLimit > 0 ? guids.Take(textureLimit).ToList() : guids;
        }

        private static string ComputeRawSha256(Texture2D texture)
        {
            using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                for (int mip = 0; mip < texture.mipmapCount; mip++)
                {
                    NativeArray<byte> data = texture.GetPixelData<byte>(mip);
                    hash.AppendData(data.ToArray());
                }

                return UnityImporterBackend.ToHex(hash.GetHashAndReset());
            }
        }

        private static void WriteHashes(string name, Dictionary<string, string> hashes)
        {
            Directory.CreateDirectory(OutputFolder);
            StringBuilder builder = new StringBuilder();
            foreach (KeyValuePair<string, string> pair in hashes.OrderBy(pair => pair.Key, StringComparer.Ordinal))
            {
                builder.Append(pair.Key).Append('\t').Append(pair.Value).Append('\n');
            }

            File.WriteAllText(Path.Combine(OutputFolder, name + ".tsv"), builder.ToString());
        }

        private static Dictionary<string, string> ReadHashes(string name)
        {
            Dictionary<string, string> hashes = new Dictionary<string, string>();
            foreach (string line in File.ReadAllLines(Path.Combine(OutputFolder, name + ".tsv")))
            {
                string[] parts = line.Split('\t');
                if (parts.Length == 2)
                {
                    hashes[parts[0]] = parts[1];
                }
            }

            return hashes;
        }

        private static string ToFullPath(string assetPath)
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return Path.Combine(projectRoot, assetPath.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}
