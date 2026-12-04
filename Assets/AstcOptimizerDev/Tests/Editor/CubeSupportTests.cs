using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace AstcOptimizerDev.Tests
{
    /// <summary>
    /// スカイボックスなどの Cube のテクスチャ（LDR）。6 面を横に並べた 1 枚として、2D と同じ仕組みで解析・表示・適用できることを確かめる。
    /// 実際の Android インポートを使う。
    /// </summary>
    public class CubeSupportTests
    {
        private const string ParentFolder = "Assets/AstcOptimizerDev";
        private const string WorkFolderName = "CubeSupportTemp";
        private const string WorkFolder = ParentFolder + "/" + WorkFolderName;
        private const string AndroidPlatform = "Android";
        private const int SourceWidth = 256;
        private const int SourceHeight = 128;
        private const int FaceCount = 6;

        private string _tempRoot;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            AndroidEnvironmentReport environment = AndroidEnvironmentValidator.Validate();
            if (!environment.CanAnalyze)
            {
                Assert.Ignore("Android 解析環境ではないため省略: " + string.Join(" / ", environment.Problems));
            }

            TestTextureGenerator.GenerateAll();
        }

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(WorkFolder))
            {
                AssetDatabase.CreateFolder(ParentFolder, WorkFolderName);
            }

            _tempRoot = Path.Combine(Path.GetTempPath(), "AstcCubeSupportTests_" + System.Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            AssetDatabase.DeleteAsset(WorkFolder);
            TemporaryTextureWorkspace.CleanupStaleSessions();
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, true);
            }
        }

        [Test]
        public void DecodeRawFaces_PlacesFacesLeftToRight_AndFlipsRows()
        {
            // 面のデータは「面の順に連結、各面は行が上から下」。R に「面 × 10 + 行 × 2 + 列」を入れる。
            const int size = 2;
            byte[] raw = new byte[FaceCount * size * size * 4];
            for (int face = 0; face < FaceCount; face++)
            {
                for (int row = 0; row < size; row++)
                {
                    for (int column = 0; column < size; column++)
                    {
                        raw[((((face * size) + row) * size) + column) * 4] = (byte)((face * 10) + (row * 2) + column);
                    }
                }
            }

            DecodedMip combined = TextureDecodeBackend.DecodeRawFaces(raw, size, size, FaceCount, TextureFormat.RGBA32, true);

            Assert.AreEqual(size * FaceCount, combined.Width);
            Assert.AreEqual(size, combined.Height);
            for (int face = 0; face < FaceCount; face++)
            {
                for (int y = 0; y < size; y++)
                {
                    for (int column = 0; column < size; column++)
                    {
                        int x = (face * size) + column;
                        int sourceRow = size - 1 - y;
                        Assert.AreEqual((face * 10) + (sourceRow * 2) + column, combined.Rgba32[((y * combined.Width) + x) * 4], $"face {face} x {column} y {y}");
                    }
                }
            }
        }

        [Test]
        public void DecodeRawFaces_SingleUncompressedFace_KeepsTheArray()
        {
            byte[] raw = new byte[4 * 4 * 4];
            DecodedMip mip = TextureDecodeBackend.DecodeRawFaces(raw, 4, 4, 1, TextureFormat.RGBA32, true);
            Assert.AreSame(raw, mip.Rgba32, "2D の参照は、今までと同じく生データをそのまま使う。");
        }

        [Test]
        public void MemoryEstimator_MultipliesByFaceCount()
        {
            long single = AstcMemoryEstimator.CalculateTotalBytes(256, 256, 9, AstcBlockFormat.Astc6x6);
            Assert.AreEqual(single, AstcMemoryEstimator.CalculateTotalBytes(256, 256, 9, AstcBlockFormat.Astc6x6, 1));
            Assert.AreEqual(single * 6, AstcMemoryEstimator.CalculateTotalBytes(256, 256, 9, AstcBlockFormat.Astc6x6, 6));
            Assert.Throws<ArgumentOutOfRangeException>(() => AstcMemoryEstimator.CalculateTotalBytes(256, 256, 9, AstcBlockFormat.Astc6x6, 0));
        }

        [Test]
        public void Analyze_Cube_ReportsFaceSize_SixFaces_AndRealPayload()
        {
            string guid = CreateCube("Sky", TextureImporterFormat.ASTC_6x6);
            Cubemap source = AssetDatabase.LoadAssetAtPath<Cubemap>(AssetDatabase.GUIDToAssetPath(guid));
            long realBytes = 0;
            for (int mip = 0; mip < source.mipmapCount; mip++)
            {
                realBytes += TextureFaces.GetRawMipLength(source, mip);
            }

            OptimizationResult result = Analyze(guid, null, null);

            Assert.AreEqual(OptimizationStatus.Compared, result.Status, result.Reason?.ToString());
            Assert.AreEqual(TextureUsage.Color, result.Usage);
            Assert.AreEqual(FaceCount, result.FaceCount);
            Assert.AreEqual(source.width, result.Width, "寸法は 1 面の寸法。");
            Assert.AreEqual(source.height, result.Height);
            Assert.AreEqual(source.mipmapCount, result.MipCount);
            Assert.AreEqual("ASTC_6x6", result.CurrentFormat);
            Assert.AreEqual(realBytes, result.CurrentBytes, "メモリは 6 面の合計で、実際のデータの大きさと一致する。");
            MipColorMetrics top = result.BaselineMetrics.ColorMips[0];
            Assert.AreEqual(result.Width * FaceCount, top.Width, "指標は、6 面を横に並べた 1 枚で測る。");
            Assert.AreEqual(result.Height, top.Height);

            Assert.AreEqual(AstcBlockFormat.All.Count, result.Candidates.Count);
            foreach (CandidateRecord record in result.Candidates)
            {
                Assert.AreEqual(CandidateEvaluationStatus.Evaluated, record.Metrics.Status, record.Candidate.Name);
                long expected = AstcMemoryEstimator.CalculateTotalBytes(result.Width, result.Height, result.MipCount, record.Candidate.Format, FaceCount);
                Assert.AreEqual(expected, record.PayloadBytes, record.Candidate.Name);
            }

            double ssim4 = Find(result, AstcBlockFormat.Astc4x4).Metrics.ColorMips[0].Ssim.Value;
            double ssim12 = Find(result, AstcBlockFormat.Astc12x12).Metrics.ColorMips[0].Ssim.Value;
            Assert.Greater(ssim4, ssim12, "ブロックが大きいほど劣化する。");
            Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot), "作業領域が残らないこと。");
        }

        [Test]
        public void Import_Cube_FacesAreAligned_AndUpright()
        {
            string guid = CreateCube("Aligned", TextureImporterFormat.ASTC_6x6);
            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(guid);
            DecodedMip reference;
            DecodedMip compressed;
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot);
                reference = TextureDecodeBackend.ReadUncompressedMip(backend.ImportReference(), 0);
                CompressionCandidate candidate = new CompressionCandidate(AstcBlockFormat.Astc4x4, CompressorQuality.Best);
                compressed = TextureDecodeBackend.DecodeMipViaGpu(backend.ImportCandidate(candidate), 0);
            }

            int size = reference.Height;
            Assert.AreEqual(size * FaceCount, reference.Width);
            Assert.AreEqual(reference.Width, compressed.Width);
            for (int face = 0; face < FaceCount; face++)
            {
                Assert.Greater(FacePsnr(reference, compressed, face, size), 30.0, $"面 {face} が参照と同じ位置・向きにあること。");
            }

            // 素材は上（空）が明るく、下（地面）が暗い。横の面（+X）は上半分が明るく、+Y の面は -Y の面より明るい。
            double sideTop = MeanRed(reference, 0, size, size / 2, size);
            double sideBottom = MeanRed(reference, 0, size, 0, size / 2);
            Assert.Greater(sideTop, sideBottom + 50, "横の面は、上が空・下が地面（行は下から上）。");
            Assert.Greater(MeanRed(reference, 2, size, 0, size), MeanRed(reference, 3, size, 0, size) + 50, "+Y の面が空、-Y の面が地面。");
        }

        [Test]
        public void Analyze_Cube_WithCache_SecondTimeImportsNothing()
        {
            string guid = CreateCube("Cached", TextureImporterFormat.ASTC_6x6);
            LocalCacheStore cache = new LocalCacheStore(Path.Combine(_tempRoot, "Cache"));

            OptimizationResult first = Analyze(guid, null, cache);
            OptimizationResult second = Analyze(guid, null, cache);
            OptimizationResult third = Analyze(guid, null, cache);

            Assert.Greater(first.Counters.ImportCount, 0);
            Assert.AreEqual(0, second.Counters.ImportCount, "2 回目はキャッシュだけで済む。");
            Assert.AreEqual(FaceCount, second.FaceCount);
            Assert.AreEqual(first.Width, second.Width);
            Assert.AreEqual(first.MipCount, second.MipCount);
            Assert.AreEqual(first.CurrentBytes, second.CurrentBytes);
            Assert.AreEqual(first.Status, second.Status);

            // 計算した直後の値とファイルから読み戻した値は、JSON の丸めで最後の桁が違うことがある（2D でも同じ）。
            Assert.AreEqual(first.BaselineMetrics.ColorMips[0].Ssim.Value, second.BaselineMetrics.ColorMips[0].Ssim.Value, 1e-12);
            Assert.AreEqual(first.BaselineMetrics.ColorMips[0].WorstTileX, second.BaselineMetrics.ColorMips[0].WorstTileX);
            CollectionAssert.AreEqual(Describe(second), Describe(third), "読み戻した結果どうしは完全に一致する。");
        }

        [Test]
        public void ApplyThenRestore_Cube_ChangesFormat_AndMetaReturnsExactly()
        {
            string guid = CreateCube("Applied", TextureImporterFormat.ASTC_4x4);
            string path = AssetDatabase.GUIDToAssetPath(guid);
            string metaBefore = File.ReadAllText(path + ".meta");
            TextureAnalysisSettings settings = new TextureAnalysisSettings
            {
                Cache = new LocalCacheStore(Path.Combine(_tempRoot, "Cache")),
                Profile = QualityProfile.CreateLoose(),
            };
            OptimizationResult result = TextureAnalyzer.Analyze(guid, settings, CancellationToken.None);
            Assert.AreEqual(OptimizationStatus.Recommend, result.Status, result.Reason?.ToString());
            CompressionCandidate recommended = result.Recommended.Value;
            TextureSettingsApplier applier = new TextureSettingsApplier(new ApplyManifestStore(Path.Combine(_tempRoot, "Transactions")));

            ApplyReport applied = applier.Apply(result, false);

            Assert.AreEqual(ApplyOutcome.Applied, applied.Outcome, applied.Message);
            Cubemap after = AssetDatabase.LoadAssetAtPath<Cubemap>(path);
            Assert.AreEqual(recommended.Format.TextureFormat, after.format);
            Assert.AreEqual(result.Width, after.width);

            ApplyReport restored = applier.Restore(guid, false);

            Assert.AreEqual(ApplyOutcome.Restored, restored.Outcome, restored.Message);
            Assert.AreEqual(metaBefore, File.ReadAllText(path + ".meta"), ".meta は適用前とバイト単位で一致する");
            Assert.AreEqual(TextureFormat.ASTC_4x4, AssetDatabase.LoadAssetAtPath<Cubemap>(path).format);
        }

        [Test]
        public void Selection_Cube_IsCollected()
        {
            string guid = CreateCube("Selected", TextureImporterFormat.ASTC_6x6);
            CollectedTargets targets = TextureSelectionCollector.FromSelection(new[] { guid });
            CollectionAssert.Contains(targets.Guids, guid);
            Assert.IsEmpty(targets.Excluded);
        }

        [Test]
        public void Analyze_CubeNormalMap_IsNotApplicable()
        {
            string guid = CreateCube("NormalCube", TextureImporterFormat.ASTC_6x6, importer => importer.textureType = TextureImporterType.NormalMap);
            OptimizationResult result = Analyze(guid, null, null);
            Assert.AreEqual(OptimizationStatus.NotApplicable, result.Status);
            StringAssert.Contains("Cube", result.Reason.ToString());
        }

        [Test]
        public void SharedWorkspace_Mixed2DAndCube_ResultsEqualStandalone_InBothOrders()
        {
            // PNG の作業コピーは 1 つを使い回すので、2D と Cube が交互に来ても、形が正しく切り替わること。
            List<string> guids = new List<string>
            {
                TextureGuid("Color_Main_512"),
                CreateCube("MixedA", TextureImporterFormat.ASTC_6x6),
                TextureGuid("Color_NoMip_256"),
                CreateCube("MixedB", TextureImporterFormat.ASTC_8x8, importer => importer.mipmapEnabled = false),
            };
            Dictionary<string, List<string>> expected = guids.ToDictionary(guid => guid, guid => Describe(Analyze(guid, null, null)));

            foreach (bool isReversed in new[] { false, true })
            {
                using (ReusableTextureWorkspace workspace = new ReusableTextureWorkspace())
                {
                    foreach (string guid in isReversed ? Enumerable.Reverse(guids) : guids)
                    {
                        CollectionAssert.AreEqual(expected[guid], Describe(Analyze(guid, workspace, null)), $"{AssetDatabase.GUIDToAssetPath(guid)} (reversed={isReversed})");
                    }
                }

                Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot), "作業領域が残らないこと。");
            }
        }

        [Test]
        public void Preview_Cube_IsSixFacesWide_AndSameAsAnalysis()
        {
            string guid = CreateCube("Preview", TextureImporterFormat.ASTC_6x6);
            CompressionCandidate candidate = new CompressionCandidate(AstcBlockFormat.Astc8x8, CompressorQuality.Best);
            DecodedMip fromAnalysis;
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, AndroidImportSnapshot.Capture(guid));
                fromAnalysis = TextureDecodeBackend.DecodeMipViaGpu(backend.ImportCandidate(candidate), 1);
            }

            using (TexturePreviewProvider provider = new TexturePreviewProvider(guid))
            {
                PreviewImage image = provider.Load(new PreviewTarget(PreviewSource.Candidate, candidate));
                Assert.AreEqual(FaceCount, image.FaceCount);
                long expectedBytes = AstcMemoryEstimator.CalculateTotalBytes(image.Width, image.Height, image.MipCount, candidate.Format, FaceCount);
                Assert.AreEqual(expectedBytes, image.PayloadBytes);
                DecodedMip mip = provider.GetMip(image, 1);
                Assert.AreEqual((image.Width / 2) * FaceCount, mip.Width);
                CollectionAssert.AreEqual(fromAnalysis.Rgba32, mip.Rgba32, "表示は、解析と同じ復号の結果を使う。");

                PreviewImage reference = provider.Load(new PreviewTarget(PreviewSource.Reference));
                Assert.AreEqual(image.Width * FaceCount, provider.GetMip(reference, 0).Width);
            }
        }

        private static OptimizationResult Analyze(string guid, ReusableTextureWorkspace workspace, LocalCacheStore cache)
        {
            TextureAnalysisSettings settings = new TextureAnalysisSettings { Workspace = workspace, Cache = cache };
            settings.Search.CompareAll = true;
            return TextureAnalyzer.Analyze(guid, settings, CancellationToken.None);
        }

        private static CandidateRecord Find(OptimizationResult result, AstcBlockFormat format)
        {
            return result.Candidates.First(record => record.Candidate.Format.Equals(format));
        }

        /// <summary>結果を、指標の全項目（キャッシュと同じ変換。double を丸めない）を含む行の並びにする。</summary>
        private static List<string> Describe(OptimizationResult result)
        {
            List<string> lines = new List<string>
            {
                $"{result.Status}/{result.Usage}/{result.Width}x{result.Height}x{result.FaceCount}/mip{result.MipCount}/{result.CurrentFormat}/{result.CurrentBytes}",
            };
            if (result.BaselineMetrics != null)
            {
                lines.Add("Current " + JsonUtility.ToJson(CacheConverter.ToCache(result.BaselineMetrics)));
            }

            foreach (CandidateRecord record in result.Candidates)
            {
                string metrics = record.Metrics != null ? JsonUtility.ToJson(CacheConverter.ToCache(record.Metrics)) : "none";
                lines.Add($"{record.Candidate.Name} {record.PayloadBytes} {metrics}");
            }

            return lines;
        }

        private static string TextureGuid(string name)
        {
            string guid = AssetDatabase.AssetPathToGUID($"{TestTextureGenerator.OutputFolder}/{name}.png");
            Assert.IsNotEmpty(guid, "テスト画像があること: " + name);
            return guid;
        }

        /// <summary>
        /// 経度と緯度で並べた空の PNG を作り、Cube としてインポートする（上半分が明るい空、下半分が暗い地面。細かい模様つき）。
        /// </summary>
        private static string CreateCube(string name, TextureImporterFormat format, Action<TextureImporter> configure = null)
        {
            string path = $"{WorkFolder}/{name}.png";
            Texture2D texture = new Texture2D(SourceWidth, SourceHeight, TextureFormat.RGBA32, false);
            try
            {
                Color32[] pixels = new Color32[SourceWidth * SourceHeight];
                for (int y = 0; y < SourceHeight; y++)
                {
                    for (int x = 0; x < SourceWidth; x++)
                    {
                        bool isSky = y >= SourceHeight / 2;
                        int wave = (int)(20f * Mathf.Sin(x * 0.2f) * Mathf.Sin(y * 0.3f));
                        bool isChecker = (((x / 8) + (y / 8)) & 1) == 0;
                        byte red = (byte)(isSky ? 200 + wave : (isChecker ? 60 : 30));
                        byte green = (byte)(isSky ? 215 + wave : (isChecker ? 50 : 25));
                        byte blue = (byte)(isSky ? 235 : (isChecker ? 40 : 20) + (x % 16));
                        pixels[(y * SourceWidth) + x] = new Color32(red, green, blue, 255);
                    }
                }

                texture.SetPixels32(pixels);
                texture.Apply(false);
                File.WriteAllBytes(path, texture.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureShape = TextureImporterShape.TextureCube;
            importer.isReadable = true;
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings(AndroidPlatform);
            android.overridden = true;
            android.format = format;
            android.compressionQuality = 50;
            importer.SetPlatformTextureSettings(android);
            configure?.Invoke(importer);
            importer.SaveAndReimport();
            return AssetDatabase.AssetPathToGUID(path);
        }

        private static double FacePsnr(DecodedMip a, DecodedMip b, int face, int size)
        {
            double sum = 0;
            for (int y = 0; y < size; y++)
            {
                for (int x = face * size; x < (face + 1) * size; x++)
                {
                    for (int channel = 0; channel < 3; channel++)
                    {
                        int index = (((y * a.Width) + x) * 4) + channel;
                        double difference = a.Rgba32[index] - b.Rgba32[index];
                        sum += difference * difference;
                    }
                }
            }

            double mse = sum / (size * size * 3);
            return mse <= 0 ? 99.0 : 10.0 * Math.Log10(255.0 * 255.0 / mse);
        }

        private static double MeanRed(DecodedMip mip, int face, int size, int fromY, int toY)
        {
            double sum = 0;
            for (int y = fromY; y < toY; y++)
            {
                for (int x = face * size; x < (face + 1) * size; x++)
                {
                    sum += mip.Rgba32[((y * mip.Width) + x) * 4];
                }
            }

            return sum / (size * (toY - fromY));
        }
    }
}
