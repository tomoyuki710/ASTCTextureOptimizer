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
    /// HDR の素材（.exr）。RGBM で符号化した ASTC と ASTC HDR の両方を、HDR の値に戻して露出を数段階変えて測ること、
    /// 候補が今の持ち方の中だけであることを確かめる。実際の Android インポートを使うテストを含む。
    /// </summary>
    public class HdrSupportTests
    {
        private const string ParentFolder = "Assets/AstcOptimizerDev";
        private const string WorkFolderName = "HdrSupportTemp";
        private const string WorkFolder = ParentFolder + "/" + WorkFolderName;
        private const string AndroidPlatform = "Android";
        private const int SourceWidth = 256;
        private const int SourceHeight = 128;

        private string _tempRoot;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            AndroidEnvironmentReport environment = AndroidEnvironmentValidator.Validate();
            if (!environment.CanAnalyze)
            {
                Assert.Ignore("Android 解析環境ではないため省略: " + string.Join(" / ", environment.Problems));
            }

            if (PlayerSettings.colorSpace != ColorSpace.Linear)
            {
                Assert.Ignore("色空間が Linear ではないため省略（HDR の素材は Linear のプロジェクトだけを扱う）。");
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

            _tempRoot = Path.Combine(Path.GetTempPath(), "AstcHdrSupportTests_" + System.Guid.NewGuid().ToString("N"));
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
        public void BlockFormat_HdrFamily_NamesMatchImporterFormat()
        {
            Assert.AreEqual(6, AstcBlockFormat.AllHdr.Count);
            foreach (AstcBlockFormat format in AstcBlockFormat.All.Concat(AstcBlockFormat.AllHdr))
            {
                Assert.AreEqual(format.ImporterFormat.ToString(), format.Name, "名前は TextureImporterFormat と同じ（適用済みかの照合に使う）。");
                Assert.AreEqual(format.TextureFormat.ToString(), format.Name);
                Assert.IsTrue(AstcBlockFormat.TryFromName(format.Name, out AstcBlockFormat byName) && byName.Equals(format));
                Assert.IsTrue(AstcBlockFormat.TryFromTextureFormat(format.TextureFormat, out AstcBlockFormat byTexture) && byTexture.Equals(format));
            }

            Assert.IsTrue(AstcBlockFormat.AllHdr.All(format => format.IsHdr));
            Assert.IsTrue(AstcBlockFormat.All.All(format => !format.IsHdr));
            Assert.IsFalse(AstcBlockFormat.Astc6x6.Equals(AstcBlockFormat.AstcHdr6x6));
            CollectionAssert.AreEqual(AstcBlockFormat.AllHdr, AstcBlockFormat.GetFamily(true));
            Assert.IsTrue(CandidateSearch.GetCandidates(SearchMode.Best, true).All(candidate => candidate.Format.IsHdr));
            Assert.IsTrue(CandidateSearch.GetCandidates(SearchMode.Best).All(candidate => !candidate.Format.IsHdr));
        }

        [Test]
        public void SelectExposures_CoversBrightToDark()
        {
            // 半分が 1.9（明るい側の端: 収まる露出は -1）、半分が 0.011（暗い側の端: 0.18 にする露出は約 +4.03 → 切り上げて +5）。
            float[] image = CreateUniformHalves(1.9f, 0.011f);
            CollectionAssert.AreEqual(new[] { -1, 0, 1, 2, 3, 4, 5 }, HdrExposure.SelectExposures(image));
        }

        [Test]
        public void SelectExposures_LowContrast_IsSingleStep()
        {
            float[] image = CreateUniformHalves(0.7f, 0.7f);
            CollectionAssert.AreEqual(new[] { -1 }, HdrExposure.SelectExposures(image));
        }

        [Test]
        public void SelectExposures_InvalidPixelsOnly_IsZero()
        {
            float[] image = { float.NaN, float.NaN, float.NaN, 1f, float.PositiveInfinity, 1f, 1f, 1f };
            CollectionAssert.AreEqual(new[] { 0 }, HdrExposure.SelectExposures(image));
        }

        [Test]
        public void SelectCoarse_ThinsOut_KeepingBothEnds()
        {
            int[] all = { -4, -3, -2, -1, 0, 1, 2, 3, 4, 5 };
            List<int> coarse = HdrExposure.SelectCoarse(all);
            Assert.AreEqual(HdrExposure.MaxStepCount, coarse.Count);
            Assert.AreEqual(-4, coarse.First());
            Assert.AreEqual(5, coarse.Last());
            CollectionAssert.IsOrdered(coarse);
            CollectionAssert.AllItemsAreUnique(coarse);
            CollectionAssert.AreEqual(new[] { 0, 1, 2 }, HdrExposure.SelectCoarse(new[] { 0, 1, 2 }), "少ないときは間引かない。");

            CollectionAssert.AreEquivalent(new[] { 2 }, HdrExposure.GetNeighbors(all, 3, new List<int> { 3, 4 }));
            CollectionAssert.IsEmpty(HdrExposure.GetNeighbors(all, 5, new List<int> { 4, 5 }), "範囲の外は測らない。");
        }

        [Test]
        public void Apply_ScalesClampsAndEncodesToSrgb()
        {
            float[] hdr =
            {
                1f, 0.25f, 0.5f, 0.3f,
                4f, -1f, float.NaN, 1f,
            };
            DecodedMip source = new DecodedMip(2, 1, hdr);

            byte[] atZero = HdrExposure.Apply(source, 0).Rgba32;
            Assert.AreEqual(255, atZero[0]);
            Assert.AreEqual(137, atZero[1], 1, "リニア 0.25 は sRGB で約 137");
            Assert.AreEqual(188, atZero[2], 1, "リニア 0.5 は sRGB で約 188");
            Assert.AreEqual(255, atZero[3], "アルファは 255");
            Assert.AreEqual(255, atZero[4], "1 を超える値は切り詰める");
            Assert.AreEqual(0, atZero[5], "負の値は 0");
            Assert.AreEqual(0, atZero[6], "NaN は 0");

            byte[] plusTwo = HdrExposure.Apply(source, 2).Rgba32;
            Assert.AreEqual(255, plusTwo[1], "0.25 × 4 = 1");
            byte[] minusOne = HdrExposure.Apply(source, -1).Rgba32;
            Assert.AreEqual(188, minusOne[0], 1, "1 × 0.5 = 0.5");
        }

        [Test]
        public void DecodeRgbm_ReturnsHdrValues()
        {
            // Unity が .exr を RGBA32 にしたときの実際の格納値と、元の値（0.134, 0.112, 0.078）。
            float[] decoded = HdrExposure.DecodeRgbm(new byte[] { 248, 229, 196, 21, 255, 255, 255, 255 });
            Assert.AreEqual(0.134f, decoded[0], 0.003f);
            Assert.AreEqual(0.112f, decoded[1], 0.003f);
            Assert.AreEqual(0.078f, decoded[2], 0.003f);
            Assert.AreEqual(1f, decoded[3]);
            Assert.AreEqual(HdrExposure.RgbmRange, decoded[4], 0.01f, "表せる上限は約 34.5");
        }

        [Test]
        public void Merge_TakesWorstValues_AndRemembersTheExposure()
        {
            MipColorMetrics good = new MipColorMetrics { Ssim = 0.99, MinTileSsim = 0.95, MeanDeltaE = 0.5, P99DeltaE = 6.0, TileSize = 32, WorstTileX = 0, WorstTileY = 0, Psnr = 40 };
            MipColorMetrics bad = new MipColorMetrics { Ssim = 0.90, MinTileSsim = 0.70, MeanDeltaE = 1.5, P99DeltaE = 4.0, TileSize = 32, WorstTileX = 64, WorstTileY = 32, Psnr = 30 };

            MipColorMetrics merged = HdrExposure.Merge(new[] { good, bad }, new[] { -2, 3 });

            Assert.AreEqual(0.90, merged.Ssim);
            Assert.AreEqual(0.70, merged.MinTileSsim);
            Assert.AreEqual(1.5, merged.MeanDeltaE);
            Assert.AreEqual(6.0, merged.P99DeltaE, "ΔE は露出ごとの最大（別の露出の値でもよい）。");
            Assert.AreEqual(30, merged.Psnr);
            Assert.AreEqual(3, merged.WorstExposure, "部分ごとの SSIM が最小だった露出。");
            Assert.AreEqual(64, merged.WorstTileX);
            Assert.AreEqual(32, merged.WorstTileY);
            Assert.IsFalse(merged.IsExactMatch);
        }

        [TestCase(true, TestName = "暗い部分だけ崩れた画像は、明るい露出が一番悪い")]
        [TestCase(false, TestName = "明るい部分だけ崩れた画像は、暗い露出が一番悪い")]
        public void Evaluate_Hdr_PicksTheExposureWhereDamageIsVisible(bool isDarkDamaged)
        {
            const int size = 128;
            float[] reference = new float[size * size * 4];
            float[] damaged = new float[size * size * 4];
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    // 左半分が暗い（0.005〜0.02）、右半分が明るい（4〜16）。
                    bool isDark = x < size / 2;
                    float value = isDark ? 0.005f + (0.015f * y / size) : 4f + (12f * y / size);
                    bool isDamaged = isDark == isDarkDamaged;
                    float noise = (((x * 7) + (y * 13)) % 5) / 5f;
                    float other = isDamaged ? value * (0.5f + noise) : value;
                    int offset = ((y * size) + x) * 4;
                    for (int channel = 0; channel < 3; channel++)
                    {
                        reference[offset + channel] = value;
                        damaged[offset + channel] = other;
                    }

                    reference[offset + 3] = 1f;
                    damaged[offset + 3] = 1f;
                }
            }

            PreparedReference prepared = new PreparedReference(TextureUsage.HdrColor, new[] { new DecodedMip(size, size, reference) }, new MetricsParameters());
            CompressionCandidate candidate = new CompressionCandidate(AstcBlockFormat.AstcHdr6x6, CompressorQuality.Best);
            Assert.Greater(prepared.Exposures.Length, HdrExposure.MaxStepCount, "テストの前提: 範囲が広く、間引きが起きる。");

            CandidateMetrics same = MipMetricsAggregator.Evaluate(prepared, new[] { new DecodedMip(size, size, (float[])reference.Clone()) }, candidate, 0, Array.Empty<double>());
            Assert.IsTrue(same.ColorMips[0].IsExactMatch);

            CandidateMetrics metrics = MipMetricsAggregator.Evaluate(prepared, new[] { new DecodedMip(size, size, damaged) }, candidate, 0, Array.Empty<double>());

            Assert.AreEqual(CandidateEvaluationStatus.Evaluated, metrics.Status);
            Assert.AreEqual(TextureUsage.HdrColor, metrics.Usage);
            MipColorMetrics top = metrics.ColorMips[0];
            Assert.Less(top.Ssim.Value, 0.99);
            CollectionAssert.Contains(prepared.Exposures, top.WorstExposure);
            if (isDarkDamaged)
            {
                Assert.Greater(top.WorstExposure, 0, "暗い部分は、露出を上げると見える。");
                Assert.Less(top.WorstTileX, size / 2, "一番悪い場所は左（暗い側）。");
            }
            else
            {
                Assert.Less(top.WorstExposure, 0, "明るい部分は、露出を下げると見える。");
                Assert.GreaterOrEqual(top.WorstTileX, size / 2, "一番悪い場所は右（明るい側）。");
            }
        }

        [TestCase(false, false, TestName = "2D、RGBM の ASTC（自動の形式）")]
        [TestCase(false, true, TestName = "2D、ASTC HDR")]
        [TestCase(true, false, TestName = "Cube、RGBM の ASTC")]
        [TestCase(true, true, TestName = "Cube、ASTC HDR")]
        public void Analyze_Hdr_StaysInTheSameFamily(bool isCube, bool isAstcHdr)
        {
            // RGBM の 2D は override なし（Unity の既定）で確かめる。
            TextureImporterFormat? format = isAstcHdr ? TextureImporterFormat.ASTC_HDR_6x6 : (isCube ? TextureImporterFormat.ASTC_6x6 : (TextureImporterFormat?)null);
            string guid = CreateHdr("Sky", isCube, format);
            string path = AssetDatabase.GUIDToAssetPath(guid);
            Texture source = TextureFaces.Load(path);
            long realBytes = 0;
            for (int mip = 0; mip < source.mipmapCount; mip++)
            {
                realBytes += TextureFaces.GetRawMipLength(source, mip);
            }

            OptimizationResult result = Analyze(guid, null, null);

            Assert.AreEqual(OptimizationStatus.Compared, result.Status, result.Reason?.ToString());
            Assert.AreEqual(TextureUsage.HdrColor, result.Usage);
            Assert.AreEqual(isAstcHdr ? "ASTC_HDR_6x6" : "ASTC_6x6", result.CurrentFormat);
            Assert.AreEqual(isAstcHdr, result.IsCurrentHdrFormat);
            Assert.AreEqual(isCube ? 6 : 1, result.FaceCount);
            Assert.AreEqual(realBytes, result.CurrentBytes, "メモリは実際のデータの大きさと一致する。");
            Assert.IsNotNull(result.HdrExposures);
            Assert.Greater(result.HdrExposures.Length, 1, "素材には太陽と暗い地面があるので、露出は複数の段になる。");
            CollectionAssert.IsOrdered(result.HdrExposures);
            MipColorMetrics top = result.BaselineMetrics.ColorMips[0];
            Assert.AreEqual(result.Width * result.FaceCount, top.Width);
            CollectionAssert.Contains(result.HdrExposures, top.WorstExposure);

            Assert.AreEqual(6, result.Candidates.Count);
            foreach (CandidateRecord record in result.Candidates)
            {
                Assert.AreEqual(isAstcHdr, record.Candidate.Format.IsHdr, "候補は今の持ち方の中だけ: " + record.Candidate.Name);
                Assert.AreEqual(CandidateEvaluationStatus.Evaluated, record.Metrics.Status, record.Candidate.Name);
                Assert.AreEqual(TextureUsage.HdrColor, record.Metrics.Usage);
            }

            double ssimSmall = Find(result, 4).Metrics.ColorMips[0].Ssim.Value;
            double ssimLarge = Find(result, 12).Metrics.ColorMips[0].Ssim.Value;
            Assert.Greater(ssimSmall, ssimLarge, "ブロックが大きいほど劣化する。");
            Assert.Greater(ssimSmall, 0.9, "4x4 は元の値に近い（復号の式が合っている）。");
            Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot), "作業領域が残らないこと。");
        }

        [Test]
        public void Decode_Hdr_KeepsValuesAboveOne_InBothFamilies()
        {
            string guid = CreateHdr("Bright", false, TextureImporterFormat.ASTC_4x4);
            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(guid);
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot);
                ImportedTexture referenceImport = backend.ImportReference(true);
                Assert.AreEqual(TextureFormat.RGBAHalf, referenceImport.Format);
                DecodedMip reference = TextureDecodeBackend.DecodeHdrMip(referenceImport, 0);
                Assert.IsTrue(reference.IsHdr);
                Assert.IsNull(reference.Rgba32);
                float referenceMax = reference.Hdr.Where((value, index) => index % 4 != 3).Max();
                Assert.Greater(referenceMax, 20f, "テストの前提: 太陽の近くは 1 を大きく超える。");

                foreach (AstcBlockFormat format in new[] { AstcBlockFormat.Astc4x4, AstcBlockFormat.AstcHdr4x4 })
                {
                    DecodedMip decoded = TextureDecodeBackend.DecodeHdrMip(backend.ImportCandidate(new CompressionCandidate(format, CompressorQuality.Best)), 0);
                    float max = decoded.Hdr.Where((value, index) => index % 4 != 3).Max();
                    Assert.Greater(max, 10f, format.Name + ": 1 を超える値が保たれる。");
                    Assert.Greater(ExposedPsnr(reference, decoded, 0), 30.0, format.Name + ": 露出 0 で参照に近い。");
                    Assert.Greater(ExposedPsnr(reference, decoded, -4), 30.0, format.Name + ": 露出 -4（明るい部分）でも参照に近い。");
                }
            }
        }

        [Test]
        public void Analyze_Hdr_WithCache_SecondTimeImportsNothing()
        {
            string guid = CreateHdr("Cached", false, TextureImporterFormat.ASTC_HDR_6x6);
            LocalCacheStore cache = new LocalCacheStore(Path.Combine(_tempRoot, "Cache"));

            OptimizationResult first = Analyze(guid, null, cache);
            OptimizationResult second = Analyze(guid, null, cache);
            OptimizationResult third = Analyze(guid, null, cache);

            Assert.Greater(first.Counters.ImportCount, 0);
            Assert.AreEqual(0, second.Counters.ImportCount, "2 回目はキャッシュだけで済む。");
            Assert.AreEqual(TextureUsage.HdrColor, second.Usage);
            CollectionAssert.AreEqual(first.HdrExposures, second.HdrExposures);
            Assert.AreEqual(first.BaselineMetrics.ColorMips[0].WorstExposure, second.BaselineMetrics.ColorMips[0].WorstExposure);
            Assert.AreEqual(first.BaselineMetrics.ColorMips[0].Ssim.Value, second.BaselineMetrics.ColorMips[0].Ssim.Value, 1e-12);
            CollectionAssert.AreEqual(Describe(second), Describe(third), "読み戻した結果どうしは完全に一致する。");

            // 今の持ち方を変えると（ASTC HDR → RGBM の ASTC）、候補は別の系統になり、前の系統の結果は混ざらない。
            SetAndroidFormat(AssetDatabase.GUIDToAssetPath(guid), TextureImporterFormat.ASTC_6x6);
            OptimizationResult switched = Analyze(guid, null, cache);
            Assert.AreEqual("ASTC_6x6", switched.CurrentFormat);
            Assert.IsTrue(switched.Candidates.All(record => !record.Candidate.Format.IsHdr));
            Assert.Greater(switched.Counters.ImportCount, 0);
        }

        [TestCase(false, TestName = "RGBM の ASTC に適用して元に戻す")]
        [TestCase(true, TestName = "ASTC HDR に適用して元に戻す")]
        public void ApplyThenRestore_Hdr_StaysInFamily_AndMetaReturnsExactly(bool isAstcHdr)
        {
            TextureImporterFormat current = isAstcHdr ? TextureImporterFormat.ASTC_HDR_4x4 : TextureImporterFormat.ASTC_4x4;
            string guid = CreateHdr("Applied", false, current);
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
            Assert.AreEqual(isAstcHdr, recommended.Format.IsHdr, "推奨は今の持ち方の中から出る。");
            TextureSettingsApplier applier = new TextureSettingsApplier(new ApplyManifestStore(Path.Combine(_tempRoot, "Transactions")));

            ApplyReport applied = applier.Apply(result, false);

            Assert.AreEqual(ApplyOutcome.Applied, applied.Outcome, applied.Message);
            Assert.AreEqual(recommended.Format.TextureFormat, AssetDatabase.LoadAssetAtPath<Texture2D>(path).format);

            ApplyReport restored = applier.Restore(guid, false);

            Assert.AreEqual(ApplyOutcome.Restored, restored.Outcome, restored.Message);
            Assert.AreEqual(metaBefore, File.ReadAllText(path + ".meta"), ".meta は適用前とバイト単位で一致する");
        }

        [Test]
        public void Analyze_HdrSource_UncompressedCurrent_IsNotApplicable()
        {
            string guid = CreateHdr("Half", false, TextureImporterFormat.RGBAHalf);
            OptimizationResult result = Analyze(guid, null, null);
            Assert.AreEqual(OptimizationStatus.NotApplicable, result.Status);
            StringAssert.Contains("RGBAHalf", result.Reason.ToString());
        }

        [Test]
        public void Analyze_HdrSource_SrgbOff_IsNotApplicable()
        {
            string guid = CreateHdr("Linear", false, TextureImporterFormat.ASTC_HDR_6x6, importer => importer.sRGBTexture = false);
            OptimizationResult result = Analyze(guid, null, null);
            Assert.AreEqual(OptimizationStatus.NotApplicable, result.Status);
            StringAssert.Contains("sRGB", result.Reason.ToString());
        }

        [Test]
        public void Analyze_LdrSource_WithAstcHdrFormat_IsStillNotApplicable()
        {
            // LDR の画像（PNG）を ASTC HDR にしている素材は、今までどおり対象外。
            string path = $"{WorkFolder}/LdrAsHdr.png";
            Assert.IsTrue(AssetDatabase.CopyAsset($"{TestTextureGenerator.OutputFolder}/Color_NoMip_256.png", path));
            SetAndroidFormat(path, TextureImporterFormat.ASTC_HDR_6x6);
            OptimizationResult result = Analyze(AssetDatabase.AssetPathToGUID(path), null, null);
            Assert.AreEqual(OptimizationStatus.NotApplicable, result.Status);
            StringAssert.Contains("ASTC_HDR_6x6", result.Reason.ToString());
        }

        [Test]
        public void SharedWorkspace_MixedLdrAndHdr_ResultsEqualStandalone_InBothOrders()
        {
            // .exr の作業コピーは 1 つを使い回すので、形（2D と Cube）と持ち方（RGBM と ASTC HDR）が入れ替わる。
            List<string> guids = new List<string>
            {
                TextureGuid("Color_Main_512"),
                CreateHdr("MixedA", false, TextureImporterFormat.ASTC_6x6),
                CreateHdr("MixedB", true, TextureImporterFormat.ASTC_HDR_8x8),
                TextureGuid("Color_NoMip_256"),
                CreateHdr("MixedC", false, TextureImporterFormat.ASTC_HDR_5x5, importer => importer.mipmapEnabled = false),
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
        public void Preview_Hdr_AppliesExposure_AndIsSameAsAnalysis()
        {
            string guid = CreateHdr("Preview", false, TextureImporterFormat.ASTC_HDR_6x6);
            CompressionCandidate candidate = new CompressionCandidate(AstcBlockFormat.AstcHdr8x8, CompressorQuality.Best);
            DecodedMip fromAnalysis;
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, AndroidImportSnapshot.Capture(guid));
                fromAnalysis = HdrExposure.Apply(TextureDecodeBackend.DecodeHdrMip(backend.ImportCandidate(candidate), 0), 2);
            }

            using (TexturePreviewProvider provider = new TexturePreviewProvider(guid))
            {
                PreviewImage image = provider.Load(new PreviewTarget(PreviewSource.Candidate, candidate));
                Assert.IsTrue(image.IsHdrSource);
                Assert.IsTrue(image.IsDisplaySrgb);
                DecodedMip bright = provider.GetMip(image, 0, 2);
                CollectionAssert.AreEqual(fromAnalysis.Rgba32, bright.Rgba32, "表示は、解析と同じ復号と露出の結果を使う。");
                Assert.AreSame(bright, provider.GetMip(image, 0, 2), "同じ露出では復号し直さない。");

                DecodedMip dark = provider.GetMip(image, 0, -2);
                CollectionAssert.AreNotEqual(bright.Rgba32, dark.Rgba32, "露出を変えると画像が変わる。");

                PreviewImage reference = provider.Load(new PreviewTarget(PreviewSource.Reference));
                Assert.AreEqual(TextureFormat.RGBAHalf, reference.Format, "HDR の参照は RGBAHalf。");
                Assert.AreEqual(image.Width, provider.GetMip(reference, 0, 2).Width);
            }
        }

        private static OptimizationResult Analyze(string guid, ReusableTextureWorkspace workspace, LocalCacheStore cache)
        {
            TextureAnalysisSettings settings = new TextureAnalysisSettings { Workspace = workspace, Cache = cache };
            settings.Search.CompareAll = true;
            return TextureAnalyzer.Analyze(guid, settings, CancellationToken.None);
        }

        private static CandidateRecord Find(OptimizationResult result, int blockSize)
        {
            return result.Candidates.First(record => record.Candidate.Format.BlockWidth == blockSize);
        }

        /// <summary>結果を、指標の全項目（キャッシュと同じ変換。double を丸めない）を含む行の並びにする。</summary>
        private static List<string> Describe(OptimizationResult result)
        {
            string exposures = result.HdrExposures != null ? string.Join(",", result.HdrExposures) : "-";
            List<string> lines = new List<string>
            {
                $"{result.Status}/{result.Usage}/{result.Width}x{result.Height}x{result.FaceCount}/mip{result.MipCount}/{result.CurrentFormat}/{result.CurrentBytes}/ev[{exposures}]",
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

        private static float[] CreateUniformHalves(float first, float second)
        {
            const int count = 1000;
            float[] image = new float[count * 4];
            for (int i = 0; i < count; i++)
            {
                float value = i < count / 2 ? first : second;
                image[i * 4] = value;
                image[(i * 4) + 1] = value;
                image[(i * 4) + 2] = value;
                image[(i * 4) + 3] = 1f;
            }

            return image;
        }

        /// <summary>
        /// 経度と緯度で並べた空の .exr を作る（上半分が空と太陽で、太陽の近くは 1 を大きく超える。下半分は暗い地面）。
        /// format が null なら Android の override なし（Unity の既定 = RGBM の ASTC）。
        /// </summary>
        private static string CreateHdr(string name, bool isCube, TextureImporterFormat? format, Action<TextureImporter> configure = null)
        {
            string path = $"{WorkFolder}/{name}.exr";
            Texture2D texture = new Texture2D(SourceWidth, SourceHeight, TextureFormat.RGBAFloat, false, true);
            try
            {
                Color[] pixels = new Color[SourceWidth * SourceHeight];
                for (int y = 0; y < SourceHeight; y++)
                {
                    for (int x = 0; x < SourceWidth; x++)
                    {
                        float u = (x + 0.5f) / SourceWidth;
                        float v = (y + 0.5f) / SourceHeight;
                        float noise = (((uint)((x * 73856093) ^ (y * 19349663)) >> 8) & 0xFF) / 255f;
                        Color color;
                        if (v > 0.5f)
                        {
                            float cloud = 0.25f * (0.5f + (0.5f * Mathf.Sin(u * 40f) * Mathf.Sin(v * 60f)));
                            float du = (u - 0.3f) * 2f;
                            float dv = v - 0.78f;
                            float distance = (du * du) + (dv * dv);
                            float sun = (60f * Mathf.Exp(-distance / 0.002f)) + (3f * Mathf.Exp(-distance / 0.02f));
                            color = new Color(0.4f + cloud + sun, 0.6f + cloud + (sun * 0.9f), 1.0f + cloud + (sun * 0.7f), 1f);
                        }
                        else
                        {
                            bool isChecker = (((x / 8) + (y / 8)) & 1) == 0;
                            float ground = 0.03f + (isChecker ? 0.08f : 0f) + (0.03f * noise);
                            color = new Color(ground * 1.2f, ground, ground * 0.7f, 1f);
                        }

                        pixels[(y * SourceWidth) + x] = color;
                    }
                }

                texture.SetPixels(pixels);
                texture.Apply(false);
                File.WriteAllBytes(path, texture.EncodeToEXR(Texture2D.EXRFlags.OutputAsFloat));
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }

            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureShape = isCube ? TextureImporterShape.TextureCube : TextureImporterShape.Texture2D;
            importer.isReadable = true;
            if (format.HasValue)
            {
                TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings(AndroidPlatform);
                android.overridden = true;
                android.format = format.Value;
                android.compressionQuality = 50;
                importer.SetPlatformTextureSettings(android);
            }

            configure?.Invoke(importer);
            importer.SaveAndReimport();
            return AssetDatabase.AssetPathToGUID(path);
        }

        private static void SetAndroidFormat(string path, TextureImporterFormat format)
        {
            TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(path);
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings(AndroidPlatform);
            android.overridden = true;
            android.format = format;
            android.compressionQuality = 50;
            importer.SetPlatformTextureSettings(android);
            importer.SaveAndReimport();
        }

        /// <summary>同じ露出を掛けた 8 ビットの画像どうしの PSNR（RGB）。</summary>
        private static double ExposedPsnr(DecodedMip a, DecodedMip b, int ev)
        {
            byte[] first = HdrExposure.Apply(a, ev).Rgba32;
            byte[] second = HdrExposure.Apply(b, ev).Rgba32;
            double sum = 0;
            long count = 0;
            for (int i = 0; i < first.Length; i++)
            {
                if (i % 4 == 3)
                {
                    continue;
                }

                double difference = first[i] - second[i];
                sum += difference * difference;
                count++;
            }

            double mse = sum / count;
            return mse <= 0 ? 99.0 : 10.0 * Math.Log10(255.0 * 255.0 / mse);
        }
    }
}
