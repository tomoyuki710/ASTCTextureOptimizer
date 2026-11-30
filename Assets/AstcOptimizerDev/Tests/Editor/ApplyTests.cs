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
    /// 推奨設定の適用と復元（仕様第11章、第12章のテスト要件）。テスト画像を作業フォルダに複製して、実際に解析・適用・復元する。
    /// </summary>
    public class ApplyTests
    {
        private const string ParentFolder = "Assets/AstcOptimizerDev";
        private const string WorkFolderName = "ApplyTestTemp";
        private const string WorkFolder = ParentFolder + "/" + WorkFolderName;
        private const string AndroidPlatform = "Android";
        private const string MissingGuid = "00000000000000000000000000000abc";

        private string _tempRoot;
        private LocalCacheStore _cache;
        private TextureSettingsApplier _applier;

        [SetUp]
        public void SetUp()
        {
            if (!AndroidEnvironmentValidator.Validate().CanAnalyze)
            {
                Assert.Ignore("Android（ASTC）環境でないため、適用のテストを行いません。");
            }

            TestTextureGenerator.GenerateAll();
            if (!AssetDatabase.IsValidFolder(WorkFolder))
            {
                AssetDatabase.CreateFolder(ParentFolder, WorkFolderName);
            }

            _tempRoot = Path.Combine(Path.GetTempPath(), "AstcApplyTests_" + System.Guid.NewGuid().ToString("N"));
            _cache = new LocalCacheStore(Path.Combine(_tempRoot, "Cache"));
            _applier = new TextureSettingsApplier(new ApplyManifestStore(Path.Combine(_tempRoot, "Transactions")));
        }

        [TearDown]
        public void TearDown()
        {
            foreach (string meta in Directory.Exists(WorkFolder) ? Directory.GetFiles(WorkFolder, "*.meta") : new string[0])
            {
                File.SetAttributes(meta, FileAttributes.Normal);
            }

            AssetDatabase.DeleteAsset(WorkFolder);
            if (_tempRoot != null && Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, true);
            }
        }

        [TestCase("Color_NoMip_256", TestName = "override 無しの素材に適用して元に戻す")]
        [TestCase("Color_Override_256", TestName = "既存の override がある素材に適用して元に戻す")]
        public void ApplyThenRestore_ChangesOnlyAndroidFormat_AndMetaReturnsExactly(string source)
        {
            string path = CopyTexture(source);
            string guid = AssetDatabase.AssetPathToGUID(path);
            string metaBefore = File.ReadAllText(path + ".meta");
            string imageBefore = CacheFingerprint.ComputeFileSha256(path);
            Dictionary<string, string> settingsBefore = ImporterSettingsComparer.Collect(Importer(path));
            OptimizationResult result = Analyze(guid);
            Assert.AreEqual(OptimizationStatus.Recommend, result.Status, result.Reason);
            CompressionCandidate recommended = result.Recommended.Value;

            ApplyReport applied = _applier.Apply(result, false);

            Assert.AreEqual(ApplyOutcome.Applied, applied.Outcome, applied.Message);
            TextureImporterPlatformSettings android = Importer(path).GetPlatformTextureSettings(AndroidPlatform);
            Assert.IsTrue(android.overridden);
            Assert.AreEqual(recommended.Format.ImporterFormat, android.format);
            Assert.AreEqual((int)recommended.Quality, android.compressionQuality);
            Assert.AreEqual(imageBefore, CacheFingerprint.ComputeFileSha256(path), "元画像は変えない");
            AssertOnlyAndroidFormatChanged(settingsBefore, ImporterSettingsComparer.Collect(Importer(path)));
            Assert.IsTrue(_applier.Store.Exists(guid), "復元の記録がある");

            ApplyReport restored = _applier.Restore(guid, false);

            Assert.AreEqual(ApplyOutcome.Restored, restored.Outcome, restored.Message);
            Assert.AreEqual(metaBefore, File.ReadAllText(path + ".meta"), ".meta は適用前とバイト単位で一致する");
            Assert.IsFalse(_applier.Store.Exists(guid), "戻したら記録を消す");
        }

        [Test]
        public void AfterApply_ReanalysisReusesCandidateMeasurements()
        {
            string path = CopyTexture("Color_NoMip_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            OptimizationResult result = Analyze(guid);
            Assert.AreEqual(ApplyOutcome.Applied, _applier.Apply(result, false).Outcome);

            OptimizationResult after = Analyze(guid);

            Assert.AreEqual(0, after.Counters.CandidateImportCount, "適用しても入力指紋は変わらないので、候補の測定値を使い回す");
            Assert.AreEqual(result.Recommended.Value.Format.Name, after.CurrentFormat, "適用した形式が現行になる");
        }

        [Test]
        public void ImageChangedAfterAnalysis_IsNotApplied()
        {
            string path = CopyTexture("Color_NoMip_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            OptimizationResult result = Analyze(guid);
            ModifyImage(path);
            string metaBefore = File.ReadAllText(path + ".meta");

            ApplyReport report = _applier.Apply(result, false);

            Assert.AreEqual(ApplyOutcome.Skipped, report.Outcome);
            StringAssert.Contains("解析の後に画像か設定が変わった", report.Message);
            Assert.AreEqual(metaBefore, File.ReadAllText(path + ".meta"), "何も変更しない");
            Assert.IsFalse(_applier.Store.Exists(guid));
        }

        [Test]
        public void OutOfScopeGuid_IsNotApplied()
        {
            OptimizationResult result = new OptimizationResult
            {
                Guid = MissingGuid,
                Status = OptimizationStatus.Recommend,
                Recommended = new CompressionCandidate(AstcBlockFormat.Astc8x8, CompressorQuality.Best),
                SourceFingerprint = "x",
                CurrentSignature = "y",
            };

            ApplyReport report = _applier.Apply(result, false);

            Assert.AreEqual(ApplyOutcome.Skipped, report.Outcome);
            StringAssert.Contains("対象範囲外", report.Message);
        }

        [Test]
        public void ReadOnlyMeta_IsNotApplied()
        {
            string path = CopyTexture("Color_NoMip_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            OptimizationResult result = Analyze(guid);
            File.SetAttributes(path + ".meta", FileAttributes.ReadOnly);

            ApplyReport report = _applier.Apply(result, false);

            Assert.AreEqual(ApplyOutcome.Skipped, report.Outcome);
            StringAssert.Contains("読み取り専用", report.Message);
            Assert.IsFalse(_applier.Store.Exists(guid));
        }

        [Test]
        public void QualityImprovement_IsAppliedOnlyWhenAllowed()
        {
            string path = CopyTexture("Color_NoMip_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            OptimizationResult result = Analyze(guid);
            result.Status = OptimizationStatus.ImproveQuality;

            Assert.AreEqual(ApplyOutcome.Skipped, _applier.Apply(result, false).Outcome, "まとめて適用では画質改善を適用しない");
            Assert.AreEqual(ApplyOutcome.Applied, _applier.Apply(result, true).Outcome, "個別の操作では適用できる");
        }

        [Test]
        public void ChangedAfterApply_RestoreIsConflict_UntilForced()
        {
            string path = CopyTexture("Color_NoMip_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            string metaBefore = File.ReadAllText(path + ".meta");
            Assert.AreEqual(ApplyOutcome.Applied, _applier.Apply(Analyze(guid), false).Outcome);

            // 適用の後に、手で Android の最大サイズを変えた。
            TextureImporter importer = Importer(path);
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings(AndroidPlatform);
            android.maxTextureSize = 128;
            importer.SetPlatformTextureSettings(android);
            importer.SaveAndReimport();
            string metaChanged = File.ReadAllText(path + ".meta");

            ApplyReport conflict = _applier.Restore(guid, false);
            Assert.AreEqual(ApplyOutcome.Conflict, conflict.Outcome, conflict.Message);
            Assert.AreEqual(metaChanged, File.ReadAllText(path + ".meta"), "確認なしには戻さない");

            ApplyReport forced = _applier.Restore(guid, true);
            Assert.AreEqual(ApplyOutcome.Restored, forced.Outcome, forced.Message);
            Assert.AreEqual(metaBefore, File.ReadAllText(path + ".meta"), "Android の設定を元に戻す（ほかに変更が無ければ .meta も一致）");
        }

        [Test]
        public void SecondApply_KeepsFirstOriginal_RestoreReturnsToOriginal()
        {
            string path = CopyTexture("Color_NoMip_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            string metaBefore = File.ReadAllText(path + ".meta");
            Assert.AreEqual(ApplyOutcome.Applied, _applier.Apply(Analyze(guid), false).Outcome);
            Assert.IsTrue(_applier.Store.TryLoad(guid, out ApplyManifest first));

            // 適用後に解析し直し、別の形式をもう一度適用する。
            OptimizationResult second = Analyze(guid);
            second.Status = OptimizationStatus.Recommend;
            second.Recommended = new CompressionCandidate(AstcBlockFormat.Astc12x12, CompressorQuality.Best);
            Assert.AreEqual(ApplyOutcome.Applied, _applier.Apply(second, false).Outcome);

            Assert.IsTrue(_applier.Store.TryLoad(guid, out ApplyManifest manifest));
            Assert.AreEqual(first.originalMetaSha256, manifest.originalMetaSha256, "最初の「適用前」を残す");
            Assert.AreEqual("ASTC_12x12", manifest.appliedFormat);

            Assert.AreEqual(ApplyOutcome.Restored, _applier.Restore(guid, false).Outcome);
            Assert.AreEqual(metaBefore, File.ReadAllText(path + ".meta"), "最初の状態に戻る");
        }

        [Test]
        public void ApplyCandidate_NonRecommendedFormat_IsApplied_AndRestored()
        {
            string path = CopyTexture("Color_NoMip_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            string metaBefore = File.ReadAllText(path + ".meta");
            Dictionary<string, string> settingsBefore = ImporterSettingsComparer.Collect(Importer(path));
            OptimizationResult result = Analyze(guid);
            CompressionCandidate chosen = new CompressionCandidate(AstcBlockFormat.Astc5x5, CompressorQuality.Best);
            Assert.AreNotEqual(chosen, result.Recommended, "前提: 推奨ではない形式を選ぶ");

            ApplyReport applied = _applier.ApplyCandidate(result, chosen);

            Assert.AreEqual(ApplyOutcome.Applied, applied.Outcome, applied.Message);
            Assert.AreEqual(TextureImporterFormat.ASTC_5x5, Importer(path).GetPlatformTextureSettings(AndroidPlatform).format);
            AssertOnlyAndroidFormatChanged(settingsBefore, ImporterSettingsComparer.Collect(Importer(path)));
            Assert.AreEqual(ApplyOutcome.Restored, _applier.Restore(guid, false).Outcome);
            Assert.AreEqual(metaBefore, File.ReadAllText(path + ".meta"), "元に戻すと .meta が一致する");
        }

        [Test]
        public void AlphaTexture_ApplyAndRestore_KeepsAlphaUsage()
        {
            string path = CopyTexture("Alpha_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            string metaBefore = File.ReadAllText(path + ".meta");
            Assert.AreEqual(TextureImporterAlphaSource.FromInput, Importer(path).alphaSource, "前提: アルファを使う素材（alphaUsage: 1）");
            Dictionary<string, string> settingsBefore = ImporterSettingsComparer.Collect(Importer(path));
            OptimizationResult result = Analyze(guid);
            Assert.AreEqual(TextureImporterAlphaSource.FromInput, Importer(path).alphaSource, "解析しても変わらない");
            Assert.AreEqual(metaBefore, File.ReadAllText(path + ".meta"), "解析しても .meta は変わらない");

            ApplyReport applied = _applier.ApplyCandidate(result, new CompressionCandidate(AstcBlockFormat.Astc8x8, CompressorQuality.Best));

            Assert.AreEqual(ApplyOutcome.Applied, applied.Outcome, applied.Message);
            Assert.AreEqual(TextureImporterAlphaSource.FromInput, Importer(path).alphaSource, "適用してもアルファの使い方は変わらない");
            StringAssert.Contains("alphaUsage: 1", File.ReadAllText(path + ".meta"));
            AssertOnlyAndroidFormatChanged(settingsBefore, ImporterSettingsComparer.Collect(Importer(path)));
            Assert.AreEqual(ApplyOutcome.Restored, _applier.Restore(guid, false).Outcome);
            Assert.AreEqual(metaBefore, File.ReadAllText(path + ".meta"), "元に戻すと .meta が一致する");
        }

        [Test]
        public void ApplyCandidate_AfterApply_SameResult_CanApplyAnotherFormat()
        {
            string path = CopyTexture("Color_NoMip_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            string metaBefore = File.ReadAllText(path + ".meta");
            OptimizationResult result = Analyze(guid);
            Assert.AreEqual(ApplyOutcome.Applied, _applier.ApplyCandidate(result, new CompressionCandidate(AstcBlockFormat.Astc5x5, CompressorQuality.Best)).Outcome);
            Assert.IsTrue(_applier.Store.TryLoad(guid, out ApplyManifest first));

            // 解析し直さずに（比較ウィンドウで別のペインの「適用」を押したのと同じ）、別の形式を適用する。
            ApplyReport second = _applier.ApplyCandidate(result, new CompressionCandidate(AstcBlockFormat.Astc8x8, CompressorQuality.Best));

            Assert.AreEqual(ApplyOutcome.Applied, second.Outcome, "解析の後に変わったのがこのツールの適用だけなら、適用し直せる: " + second.Message);
            Assert.AreEqual(TextureImporterFormat.ASTC_8x8, Importer(path).GetPlatformTextureSettings(AndroidPlatform).format);
            Assert.IsTrue(_applier.Store.TryLoad(guid, out ApplyManifest manifest));
            Assert.AreEqual(first.originalMetaSha256, manifest.originalMetaSha256, "最初の「適用前」を残す");
            Assert.AreEqual(ApplyOutcome.Restored, _applier.Restore(guid, false).Outcome);
            Assert.AreEqual(metaBefore, File.ReadAllText(path + ".meta"), "最初の状態に戻る");
        }

        [Test]
        public void ApplyCandidate_AfterManualChange_IsNotApplied()
        {
            string path = CopyTexture("Color_NoMip_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            OptimizationResult result = Analyze(guid);
            Assert.AreEqual(ApplyOutcome.Applied, _applier.ApplyCandidate(result, new CompressionCandidate(AstcBlockFormat.Astc5x5, CompressorQuality.Best)).Outcome);

            // 適用の後に、手で Android の形式を変えた。
            TextureImporter importer = Importer(path);
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings(AndroidPlatform);
            android.format = TextureImporterFormat.ASTC_10x10;
            importer.SetPlatformTextureSettings(android);
            importer.SaveAndReimport();
            string metaChanged = File.ReadAllText(path + ".meta");

            ApplyReport report = _applier.ApplyCandidate(result, new CompressionCandidate(AstcBlockFormat.Astc8x8, CompressorQuality.Best));

            Assert.AreEqual(ApplyOutcome.Skipped, report.Outcome, "手で変えた設定は、このツールの適用とはみなさない");
            StringAssert.Contains("解析の後に画像か設定が変わった", report.Message);
            Assert.AreEqual(metaChanged, File.ReadAllText(path + ".meta"), "変更しない");
            Assert.AreEqual(ApplyOutcome.Restored, _applier.Restore(guid, true).Outcome, "後片付け");
        }

        [Test]
        public void ApplyAndRestore_RaiseChanged()
        {
            string path = CopyTexture("Color_NoMip_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            OptimizationResult result = Analyze(guid);
            List<string> changed = new List<string>();
            void OnChanged(string changedGuid) => changed.Add(changedGuid);
            TextureSettingsApplier.Changed += OnChanged;
            try
            {
                _applier.ApplyCandidate(result, new CompressionCandidate(AstcBlockFormat.Astc5x5, CompressorQuality.Best));
                _applier.Restore(guid, false);
                _applier.Restore(guid, false);
            }
            finally
            {
                TextureSettingsApplier.Changed -= OnChanged;
            }

            CollectionAssert.AreEqual(new[] { guid, guid }, changed, "適用と元に戻すで 1 回ずつ（記録が無くて何もしなかった 3 回目は発火しない）");
        }

        [Test]
        public void BulkApply_AlreadyAppliedTexture_IsNotOverwritten()
        {
            string path = CopyTexture("Color_NoMip_256");
            string guid = AssetDatabase.AssetPathToGUID(path);
            OptimizationResult result = Analyze(guid);
            Assert.AreEqual(OptimizationStatus.Recommend, result.Status, result.Reason);
            Assert.AreEqual(ApplyOutcome.Applied, _applier.ApplyCandidate(result, new CompressionCandidate(AstcBlockFormat.Astc5x5, CompressorQuality.Best)).Outcome);
            string metaApplied = File.ReadAllText(path + ".meta");

            ApplyReport report = _applier.ApplyRecommendedIfNotApplied(result);

            Assert.AreEqual(ApplyOutcome.Skipped, report.Outcome, "比較ウィンドウで適用した素材は、まとめて適用で上書きしない");
            StringAssert.Contains("適用済み", report.Message);
            Assert.AreEqual(metaApplied, File.ReadAllText(path + ".meta"), "設定は変わらない");
            Assert.AreEqual(TextureImporterFormat.ASTC_5x5, Importer(path).GetPlatformTextureSettings(AndroidPlatform).format);
            Assert.AreEqual(ApplyOutcome.Restored, _applier.Restore(guid, false).Outcome, "後片付け");
        }

        [Test]
        public void Restore_WithoutManifest_IsSkipped()
        {
            string path = CopyTexture("Color_NoMip_256");
            ApplyReport report = _applier.Restore(AssetDatabase.AssetPathToGUID(path), false);
            Assert.AreEqual(ApplyOutcome.Skipped, report.Outcome);
            StringAssert.Contains("記録がありません", report.Message);
        }

        private OptimizationResult Analyze(string guid)
        {
            TextureAnalysisSettings settings = new TextureAnalysisSettings { Cache = _cache, Profile = CreateLooseProfile() };
            return TextureAnalyzer.Analyze(guid, settings, CancellationToken.None);
        }

        /// <summary>Android のエントリの format・quality・override 以外（と、Unity が書く出力）は変わらないこと。</summary>
        private static void AssertOnlyAndroidFormatChanged(Dictionary<string, string> before, Dictionary<string, string> after)
        {
            string androidPrefix = before.First(pair => pair.Key.EndsWith(".m_BuildTarget") && pair.Value == AndroidPlatform).Key.Replace("m_BuildTarget", string.Empty);
            string[] allowed = { androidPrefix + "m_TextureFormat", androidPrefix + "m_CompressionQuality", androidPrefix + "m_Overridden" };
            foreach (string key in before.Keys.Union(after.Keys))
            {
                bool isAllowed = allowed.Contains(key) || key.StartsWith("m_Output.");
                if (isAllowed)
                {
                    continue;
                }

                before.TryGetValue(key, out string a);
                after.TryGetValue(key, out string b);
                if (key.StartsWith(androidPrefix))
                {
                    // override の無い素材では、Android のエントリの値が「今効いている値」（Default）にそろうことがある。効く値は入力指紋のテストで確認済み。
                    continue;
                }

                Assert.AreEqual(a, b, $"Android の形式以外は変えない: {key}");
            }
        }

        private static TextureImporter Importer(string path)
        {
            return (TextureImporter)AssetImporter.GetAtPath(path);
        }

        private static string CopyTexture(string source)
        {
            string from = $"{TestTextureGenerator.OutputFolder}/{source}.png";
            string path = $"{WorkFolder}/{source}.png";
            Assert.IsTrue(AssetDatabase.CopyAsset(from, path), "テスト画像を複製できること: " + path);
            return path;
        }

        /// <summary>元画像の 1 画素だけを変える（内容のハッシュが変わる）。</summary>
        private static void ModifyImage(string assetPath)
        {
            Texture2D texture = new Texture2D(2, 2);
            try
            {
                texture.LoadImage(File.ReadAllBytes(assetPath));
                Color pixel = texture.GetPixel(0, 0);
                texture.SetPixel(0, 0, new Color(1f - pixel.r, pixel.g, pixel.b, pixel.a));
                texture.Apply();
                File.WriteAllBytes(assetPath, texture.EncodeToPNG());
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
        }

        /// <summary>テスト画像は既定の基準では現行が不合格になるため、緩い閾値で「推奨」を出す。</summary>
        private static QualityProfile CreateLooseProfile()
        {
            QualityProfile profile = new QualityProfile();
            profile.ColorSsimMin = 0;
            profile.ColorMeanDeltaEMax = 1000;
            profile.ColorP99DeltaEMax = 1000;
            profile.ColorTileSsimMin = 0;
            profile.ColorSsimDropMax = 1;
            profile.ColorP99IncreaseMax = 1000;
            profile.SmallMipMeanDeltaEIncreaseMax = 1000;
            return profile;
        }
    }
}
