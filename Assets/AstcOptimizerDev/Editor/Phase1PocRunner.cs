using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AstcTextureOptimizer.Editor;
using UnityEditor;
using UnityEngine;

namespace AstcOptimizerDev
{
    /// <summary>
    /// Phase 1 PoC（仕様第5章・第13章）: 1 枚のテクスチャについて参照・現行・6形式x3Quality をインポートし、
    /// 形式/寸法/mip/バイト数・復号経路の一致・再現性・EditorUtility.CompressTexture との等価性を記録する。
    /// 結果は Library/ASTCTextureOptimizer/PoC/ に保存する。元アセットは変更しない。
    /// </summary>
    public static class Phase1PocRunner
    {
        public const string OutputFolder = "Library/ASTCTextureOptimizer/PoC";

        [Serializable]
        public sealed class CandidateRecord
        {
            public string candidate;
            public string actualFormat;
            public string graphicsFormat;
            public bool formatMatches;
            public bool dimensionsMatchReference;
            public bool mipCountMatchesReference;
            public bool srgbMatchesReference;
            public bool bytesMatchEstimator;
            public long totalBytes;
            public long estimatedBytes;
            public string rawSha256;
            public List<string> mipSha256 = new List<string>();
            public bool gpuEqualsCpu;
            public string cpuDecodeError;
            public int gpuCpuMaxAbsDiff;
            public bool directBlitEqualsGpuMip0;
            public List<string> psnrByMip = new List<string>();
            public string compressTextureFormat;
            public bool compressTextureBytesEqual;
            public int compressTextureEqualMips;
            public string compressTextureError;
            public double importSeconds;
        }

        [Serializable]
        public sealed class TextureRecord
        {
            public string assetPath;
            public string unityVersion;
            public string environment;
            public string sourceFileSha256Before;
            public string sourceMetaSha256Before;
            public string sourceFileSha256After;
            public string sourceMetaSha256After;
            public bool hasAndroidOverride;
            public string automaticFormat;
            public string effectiveFormat;
            public int effectiveQuality;
            public int effectiveMaxTextureSize;
            public string effectiveResizeAlgorithm;
            public string textureType;
            public bool sRGB;
            public List<string> importerDifferences = new List<string>();
            public int referenceWidth;
            public int referenceHeight;
            public int referenceMipCount;
            public string referenceFormat;
            public string referenceGraphicsFormat;
            public bool referenceGpuReadbackExact;
            public string currentFormat;
            public string currentGraphicsFormat;
            public int currentWidth;
            public int currentHeight;
            public int currentMipCount;
            public string currentRawSha256;
            public string currentMatchesCandidate;
            public List<string> currentPsnrByMip = new List<string>();
            public List<CandidateRecord> candidates = new List<CandidateRecord>();
            public string reproCandidate;
            public bool reproSameSessionEqual;
            public bool nonReadableDecodeEqual;
            public string crossSessionResult;
            public double totalSeconds;
        }

        [Serializable]
        private sealed class HashSnapshot
        {
            public string unityVersion;
            public List<string> keys = new List<string>();
            public List<string> hashes = new List<string>();
        }

        [MenuItem("Tools/ASTC Texture Optimizer/Dev/Run Phase 1 PoC (All Test Textures)")]
        private static void InspectorRunAll()
        {
            foreach (string path in TestTextureGenerator.GetAllAssetPaths())
            {
                Debug.Log(Run(path));
            }
        }

        /// <summary>1 枚分の PoC を実行し、マークダウンの要約を返す。</summary>
        public static string Run(string assetPath)
        {
            AndroidEnvironmentReport environment = AndroidEnvironmentValidator.Validate();
            if (!environment.CanAnalyze)
            {
                return "解析不可:\n" + environment.Describe();
            }

            string guid = AssetDatabase.AssetPathToGUID(assetPath);
            ScopeCheckResult scope = TextureTargetScope.ResolveGuid(guid);
            if (!scope.IsInScope)
            {
                return $"対象範囲外: {assetPath} ({scope.Describe()})";
            }

            DateTime started = DateTime.UtcNow;
            TextureRecord record = new TextureRecord
            {
                assetPath = scope.Path,
                unityVersion = Application.unityVersion,
                environment = environment.Describe(),
                sourceFileSha256Before = FileSha256(scope.Path),
                sourceMetaSha256Before = FileSha256(scope.Path + ".meta"),
            };

            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(guid);
            record.hasAndroidOverride = snapshot.HasAndroidOverride;
            record.automaticFormat = snapshot.AutomaticFormat.ToString();
            record.effectiveFormat = snapshot.EffectiveFormat.ToString();
            record.effectiveQuality = snapshot.EffectiveCompressionQuality;
            record.effectiveMaxTextureSize = snapshot.EffectiveMaxTextureSize;
            record.effectiveResizeAlgorithm = snapshot.EffectiveResizeAlgorithm.ToString();
            record.textureType = snapshot.TextureType.ToString();
            record.sRGB = snapshot.IsSrgb;

            Dictionary<string, string> sessionHashes = new Dictionary<string, string>();
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot) { IsRawHashEnabled = true };

                // 現行版（設定の等価性も確認）。
                ImportedTexture current = backend.ImportCurrent();
                TextureImporter sourceImporter = (TextureImporter)AssetImporter.GetAtPath(scope.Path);
                record.importerDifferences = ImporterSettingsComparer.FindDifferences(sourceImporter, backend.GetWorkingImporter(), new[] { "m_IsReadable" });
                record.currentFormat = current.Format.ToString();
                record.currentGraphicsFormat = current.GraphicsFormat.ToString();
                record.currentWidth = current.Width;
                record.currentHeight = current.Height;
                record.currentMipCount = current.MipCount;
                record.currentRawSha256 = current.RawSha256;
                List<DecodedMip> currentDecoded = DecodeAllMipsGpu(current);

                // 非圧縮参照。
                ImportedTexture reference = backend.ImportReference();
                record.referenceWidth = reference.Width;
                record.referenceHeight = reference.Height;
                record.referenceMipCount = reference.MipCount;
                record.referenceFormat = reference.Format.ToString();
                record.referenceGraphicsFormat = reference.GraphicsFormat.ToString();
                List<DecodedMip> referenceMips = new List<DecodedMip>();
                bool readbackExact = true;
                for (int mip = 0; mip < reference.MipCount; mip++)
                {
                    DecodedMip raw = TextureDecodeBackend.ReadUncompressedMip(((Texture2D)reference.Texture), mip);
                    referenceMips.Add(raw);
                    DecodedMip viaGpu = TextureDecodeBackend.DecodeMipViaGpu(((Texture2D)reference.Texture), mip);
                    readbackExact &= MaxAbsDiff(raw, viaGpu) == 0;
                }

                record.referenceGpuReadbackExact = readbackExact;
                for (int mip = 0; mip < currentDecoded.Count && mip < referenceMips.Count; mip++)
                {
                    record.currentPsnrByMip.Add(FormatPsnr(referenceMips[mip], currentDecoded[mip]));
                }

                // 6 形式 x 3 Quality。
                foreach (AstcBlockFormat format in AstcBlockFormat.All)
                {
                    foreach (CompressorQuality quality in new[] { CompressorQuality.Fast, CompressorQuality.Normal, CompressorQuality.Best })
                    {
                        CompressionCandidate candidate = new CompressionCandidate(format, quality);
                        CandidateRecord candidateRecord = EvaluateCandidate(backend, candidate, reference, referenceMips);
                        record.candidates.Add(candidateRecord);
                        sessionHashes[candidate.Name] = candidateRecord.rawSha256;

                        // 形式も一致する場合のみ同一とみなす（NPOT 等で双方が非圧縮になった場合の誤判定を防ぐ）。
                        bool isSameBytes = current.RawSha256 != null && current.RawSha256 == candidateRecord.rawSha256;
                        bool isCurrentEquivalent = isSameBytes && candidateRecord.formatMatches && current.Format == candidate.Format.TextureFormat;
                        if (isCurrentEquivalent)
                        {
                            record.currentMatchesCandidate = candidate.Name;
                        }
                    }
                }

                // 同一セッション内の再現性と isReadable の影響。
                CompressionCandidate reproCandidate = new CompressionCandidate(AstcBlockFormat.Astc6x6, CompressorQuality.Best);
                record.reproCandidate = reproCandidate.Name;
                ImportedTexture again = backend.ImportCandidate(reproCandidate);
                record.reproSameSessionEqual = again.RawSha256 == sessionHashes[reproCandidate.Name];
                DecodedMip readableMip0 = TextureDecodeBackend.DecodeMipViaGpu(((Texture2D)again.Texture), 0);
                ImportedTexture nonReadable = backend.ImportCandidate(reproCandidate, false);
                DecodedMip nonReadableMip0 = TextureDecodeBackend.DecodeMip0ViaDirectBlit(((Texture2D)nonReadable.Texture));
                record.nonReadableDecodeEqual = MaxAbsDiff(readableMip0, nonReadableMip0) == 0;
            }

            record.crossSessionResult = CompareWithPreviousSession(scope.Path, sessionHashes);
            record.sourceFileSha256After = FileSha256(scope.Path);
            record.sourceMetaSha256After = FileSha256(scope.Path + ".meta");
            record.totalSeconds = (DateTime.UtcNow - started).TotalSeconds;

            Directory.CreateDirectory(OutputFolder);
            string jsonPath = $"{OutputFolder}/phase1_{Path.GetFileNameWithoutExtension(scope.Path)}.json";
            File.WriteAllText(jsonPath, JsonUtility.ToJson(record, true), new UTF8Encoding(false));
            return BuildMarkdown(record, jsonPath);
        }

        private static CandidateRecord EvaluateCandidate(UnityImporterBackend backend, CompressionCandidate candidate, ImportedTexture reference, List<DecodedMip> referenceMips)
        {
            DateTime importStarted = DateTime.UtcNow;
            ImportedTexture imported = backend.ImportCandidate(candidate);
            CandidateRecord record = new CandidateRecord
            {
                candidate = candidate.Name,
                importSeconds = (DateTime.UtcNow - importStarted).TotalSeconds,
                actualFormat = imported.Format.ToString(),
                graphicsFormat = imported.GraphicsFormat.ToString(),
                formatMatches = imported.Format == candidate.Format.TextureFormat,
                dimensionsMatchReference = imported.Width == reference.Width && imported.Height == reference.Height,
                mipCountMatchesReference = imported.MipCount == reference.MipCount,
                srgbMatchesReference = imported.IsSrgb == reference.IsSrgb,
                totalBytes = imported.TotalBytes,
                estimatedBytes = AstcMemoryEstimator.CalculateTotalBytes(imported.Width, imported.Height, imported.MipCount, candidate.Format),
                rawSha256 = imported.RawSha256,
            };

            bool perMipBytesMatch = true;
            List<byte[]> importerMipBytes = new List<byte[]>();
            for (int mip = 0; mip < imported.MipCount; mip++)
            {
                byte[] bytes = ((Texture2D)imported.Texture).GetPixelData<byte>(mip).ToArray();
                importerMipBytes.Add(bytes);
                record.mipSha256.Add(Sha256(bytes));
                int width = AstcMemoryEstimator.GetMipWidth(imported.Width, mip);
                int height = AstcMemoryEstimator.GetMipHeight(imported.Height, mip);
                perMipBytesMatch &= bytes.LongLength == AstcMemoryEstimator.CalculateMipBytes(width, height, candidate.Format);
            }

            record.bytesMatchEstimator = perMipBytesMatch && record.totalBytes == record.estimatedBytes;

            if (!record.formatMatches)
            {
                return record;
            }

            // 復号経路 A（GPU）と B（CPU）を全 mip で照合し、A で PSNR を計算する。
            bool gpuEqualsCpu = true;
            int maxDiff = 0;
            DecodedMip gpuMip0 = null;
            for (int mip = 0; mip < imported.MipCount; mip++)
            {
                DecodedMip gpu = TextureDecodeBackend.DecodeMipViaGpu(((Texture2D)imported.Texture), mip);
                if (mip == 0)
                {
                    gpuMip0 = gpu;
                }

                if (mip < referenceMips.Count)
                {
                    record.psnrByMip.Add(FormatPsnr(referenceMips[mip], gpu));
                }

                if (record.cpuDecodeError != null)
                {
                    continue;
                }

                try
                {
                    DecodedMip cpu = TextureDecodeBackend.DecodeMipViaCpu(((Texture2D)imported.Texture), mip);
                    int diff = MaxAbsDiff(gpu, cpu);
                    maxDiff = Math.Max(maxDiff, diff);
                    gpuEqualsCpu &= diff == 0;
                }
                catch (Exception exception)
                {
                    record.cpuDecodeError = exception.GetType().Name + ": " + exception.Message;
                    gpuEqualsCpu = false;
                }
            }

            record.gpuEqualsCpu = gpuEqualsCpu;
            record.gpuCpuMaxAbsDiff = maxDiff;
            record.directBlitEqualsGpuMip0 = MaxAbsDiff(TextureDecodeBackend.DecodeMip0ViaDirectBlit(((Texture2D)imported.Texture)), gpuMip0) == 0;

            CompareWithEditorUtility(record, candidate, reference, referenceMips, importerMipBytes);
            return record;
        }

        /// <summary>
        /// 第5.4節: 非圧縮参照の独立コピーを EditorUtility.CompressTexture で圧縮し、importer 出力と mip ごとにバイト比較する。
        /// </summary>
        private static void CompareWithEditorUtility(CandidateRecord record, CompressionCandidate candidate, ImportedTexture reference, List<DecodedMip> referenceMips, List<byte[]> importerMipBytes)
        {
            Texture2D copy = new Texture2D(reference.Width, reference.Height, TextureFormat.RGBA32, reference.MipCount, !reference.IsSrgb);
            try
            {
                // reference.Texture は候補の再インポートで中身が置き換わるため、保持済みの参照 RGBA コピーを使う。
                for (int mip = 0; mip < reference.MipCount; mip++)
                {
                    copy.SetPixelData(referenceMips[mip].Rgba32, mip);
                }

                copy.Apply(false, false);
                EditorUtility.CompressTexture(copy, candidate.Format.TextureFormat, (int)candidate.Quality);
                record.compressTextureFormat = copy.format.ToString();
                if (copy.format != candidate.Format.TextureFormat)
                {
                    record.compressTextureError = "要求形式に圧縮されなかった（失敗扱い）";
                    return;
                }

                int equalMips = 0;
                for (int mip = 0; mip < reference.MipCount && mip < importerMipBytes.Count; mip++)
                {
                    byte[] bytes = copy.GetPixelData<byte>(mip).ToArray();
                    if (BytesEqual(bytes, importerMipBytes[mip]))
                    {
                        equalMips++;
                    }
                }

                record.compressTextureEqualMips = equalMips;
                record.compressTextureBytesEqual = equalMips == reference.MipCount;
            }
            catch (Exception exception)
            {
                record.compressTextureError = exception.GetType().Name + ": " + exception.Message;
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(copy);
            }
        }

        private static List<DecodedMip> DecodeAllMipsGpu(ImportedTexture imported)
        {
            List<DecodedMip> result = new List<DecodedMip>();
            for (int mip = 0; mip < imported.MipCount; mip++)
            {
                result.Add(TextureDecodeBackend.DecodeMipViaGpu(((Texture2D)imported.Texture), mip));
            }

            return result;
        }

        /// <summary>
        /// 別セッション（Editor 再起動後）との比較。初回は保存のみ、2 回目以降は前回保存分と比較する（上書きしない）。
        /// </summary>
        private static string CompareWithPreviousSession(string assetPath, Dictionary<string, string> sessionHashes)
        {
            Directory.CreateDirectory(OutputFolder);
            string hashPath = $"{OutputFolder}/hashes_{Path.GetFileNameWithoutExtension(assetPath)}.json";
            if (!File.Exists(hashPath))
            {
                HashSnapshot snapshot = new HashSnapshot { unityVersion = Application.unityVersion };
                foreach (KeyValuePair<string, string> pair in sessionHashes)
                {
                    snapshot.keys.Add(pair.Key);
                    snapshot.hashes.Add(pair.Value);
                }

                File.WriteAllText(hashPath, JsonUtility.ToJson(snapshot, true), new UTF8Encoding(false));
                return "初回: ハッシュを保存（Editor 再起動後に再実行して比較）";
            }

            HashSnapshot previous = JsonUtility.FromJson<HashSnapshot>(File.ReadAllText(hashPath));
            int matched = 0;
            List<string> mismatched = new List<string>();
            for (int i = 0; i < previous.keys.Count; i++)
            {
                bool exists = sessionHashes.TryGetValue(previous.keys[i], out string hash);
                if (exists && hash == previous.hashes[i])
                {
                    matched++;
                }
                else
                {
                    mismatched.Add(previous.keys[i]);
                }
            }

            string detail = mismatched.Count > 0 ? " 不一致: " + string.Join(", ", mismatched) : string.Empty;
            return $"前回セッション（{previous.unityVersion}）と {matched}/{previous.keys.Count} 一致{detail}";
        }

        private static string BuildMarkdown(TextureRecord record, string jsonPath)
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine($"### {record.assetPath}");
            builder.AppendLine($"- 種類: {record.textureType}, sRGB: {record.sRGB}, Android override: {record.hasAndroidOverride}, Automatic: {record.automaticFormat}, 実効: {record.effectiveFormat}/{record.effectiveQuality}, maxSize: {record.effectiveMaxTextureSize}, resize: {record.effectiveResizeAlgorithm}");
            builder.AppendLine($"- 参照: {record.referenceWidth}x{record.referenceHeight}, mip {record.referenceMipCount}, {record.referenceFormat} ({record.referenceGraphicsFormat}), GPU readback 完全一致: {record.referenceGpuReadbackExact}");
            builder.AppendLine($"- 現行: {record.currentWidth}x{record.currentHeight}, mip {record.currentMipCount}, {record.currentFormat} ({record.currentGraphicsFormat}), 同一バイトの候補: {record.currentMatchesCandidate ?? "なし"}, PSNR(mip0): {(record.currentPsnrByMip.Count > 0 ? record.currentPsnrByMip[0] : "-")}");
            builder.AppendLine($"- Importer 設定差分（m_IsReadable 除く）: {(record.importerDifferences.Count == 0 ? "なし" : string.Join("; ", record.importerDifferences))}");
            builder.AppendLine($"- 再現性（同一セッション, {record.reproCandidate}）: {record.reproSameSessionEqual}, 非 readable との復号一致: {record.nonReadableDecodeEqual}, 別セッション: {record.crossSessionResult}");
            builder.AppendLine($"- 元ファイル不変: {record.sourceFileSha256Before == record.sourceFileSha256After}, 元 .meta 不変: {record.sourceMetaSha256Before == record.sourceMetaSha256After}, 所要: {record.totalSeconds.ToString("F1", CultureInfo.InvariantCulture)} 秒");
            builder.AppendLine();
            builder.AppendLine("| 候補 | 実形式 | 形式一致 | 寸法/mip/sRGB一致 | bytes | 計算式一致 | GPU=CPU | 直接Blit=GPU | PSNR mip0 | PSNR 最終mip | CompressTexture 一致mip |");
            builder.AppendLine("|---|---|---|---|---|---|---|---|---|---|---|");
            foreach (CandidateRecord candidate in record.candidates)
            {
                bool layoutMatches = candidate.dimensionsMatchReference && candidate.mipCountMatchesReference && candidate.srgbMatchesReference;
                string psnr0 = candidate.psnrByMip.Count > 0 ? candidate.psnrByMip[0] : "-";
                string psnrLast = candidate.psnrByMip.Count > 0 ? candidate.psnrByMip[candidate.psnrByMip.Count - 1] : "-";
                string cpu = candidate.cpuDecodeError != null ? "CPU不可" : (candidate.gpuEqualsCpu ? "一致" : $"差{candidate.gpuCpuMaxAbsDiff}");
                string compress = candidate.compressTextureError ?? $"{candidate.compressTextureEqualMips}/{candidate.mipSha256.Count}";
                builder.AppendLine($"| {candidate.candidate} | {candidate.actualFormat} | {candidate.formatMatches} | {layoutMatches} | {candidate.totalBytes} | {candidate.bytesMatchEstimator} | {cpu} | {candidate.directBlitEqualsGpuMip0} | {psnr0} | {psnrLast} | {compress} |");
            }

            builder.AppendLine();
            builder.AppendLine($"詳細: {jsonPath}");
            return builder.ToString();
        }

        /// <summary>PSNR（RGB 各チャンネルの MSE を 0..1 で平均。完全一致は inf）。診断用。</summary>
        private static string FormatPsnr(DecodedMip reference, DecodedMip candidate)
        {
            if (reference.Width != candidate.Width || reference.Height != candidate.Height)
            {
                return "寸法不一致";
            }

            double sum = 0;
            byte[] a = reference.Rgba32;
            byte[] b = candidate.Rgba32;
            for (int i = 0; i < a.Length; i += 4)
            {
                for (int c = 0; c < 3; c++)
                {
                    double d = (a[i + c] - b[i + c]) / 255.0;
                    sum += d * d;
                }
            }

            double mse = sum / ((a.Length / 4) * 3.0);
            if (mse == 0)
            {
                return "inf";
            }

            return (10.0 * Math.Log10(1.0 / mse)).ToString("F2", CultureInfo.InvariantCulture);
        }

        private static int MaxAbsDiff(DecodedMip a, DecodedMip b)
        {
            if (a == null || b == null || a.Rgba32.Length != b.Rgba32.Length)
            {
                return int.MaxValue;
            }

            int max = 0;
            for (int i = 0; i < a.Rgba32.Length; i++)
            {
                max = Math.Max(max, Math.Abs(a.Rgba32[i] - b.Rgba32[i]));
            }

            return max;
        }

        private static bool BytesEqual(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
            {
                return false;
            }

            for (int i = 0; i < a.Length; i++)
            {
                if (a[i] != b[i])
                {
                    return false;
                }
            }

            return true;
        }

        private static string FileSha256(string path)
        {
            return File.Exists(path) ? Sha256(File.ReadAllBytes(path)) : null;
        }

        private static string Sha256(byte[] bytes)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return UnityImporterBackend.ToHex(sha.ComputeHash(bytes));
            }
        }
    }
}
