using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;

namespace AstcOptimizerDev.Tests
{
    /// <summary>
    /// 入力指紋の正規化（Phase 4）: 推奨の適用（今効いている値から override を作る）と復元で入力指紋が変わらず、
    /// 実効の設定が変われば変わること。
    /// </summary>
    public class FingerprintNormalizationTests
    {
        private const string ParentFolder = "Assets/AstcOptimizerDev";
        private const string WorkFolderName = "FingerprintTestTemp";
        private const string WorkFolder = ParentFolder + "/" + WorkFolderName;
        private const string AndroidPlatform = "Android";

        [SetUp]
        public void SetUp()
        {
            TestTextureGenerator.GenerateAll();
            if (!AssetDatabase.IsValidFolder(WorkFolder))
            {
                AssetDatabase.CreateFolder(ParentFolder, WorkFolderName);
            }
        }

        [TearDown]
        public void TearDown()
        {
            AssetDatabase.DeleteAsset(WorkFolder);
        }

        [TestCase("Color_NoMip_256", TestName = "override 無し（Android エントリは overridden 0）")]
        [TestCase("Color_Override_256", TestName = "既存の override あり")]
        public void ApplyAndRestore_KeepFingerprint_ChangeOnlyCurrentSignature(string source)
        {
            TextureImporter importer = CopyTexture(source);
            string fingerprint = CacheFingerprint.ComputeSettingsSignature(importer);
            string current = CacheFingerprint.ComputeCurrentSignature(importer);
            TextureImporterPlatformSettings original = new TextureImporterPlatformSettings();
            importer.GetPlatformTextureSettings(AndroidPlatform).CopyTo(original);

            // 適用と同じ作り方: 今効いている値（override があればそれ、無ければ Default）を土台に形式と品質だけを変える。
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings(AndroidPlatform);
            TextureImporterPlatformSettings applied = new TextureImporterPlatformSettings();
            (android.overridden ? android : importer.GetDefaultPlatformTextureSettings()).CopyTo(applied);
            applied.name = AndroidPlatform;
            applied.overridden = true;
            applied.format = TextureImporterFormat.ASTC_8x8;
            applied.compressionQuality = 100;
            importer.SetPlatformTextureSettings(applied);
            importer.SaveAndReimport();

            Assert.AreEqual(fingerprint, CacheFingerprint.ComputeSettingsSignature(importer), "適用しても入力指紋は変わらない（候補を使い回せる）");
            Assert.AreNotEqual(current, CacheFingerprint.ComputeCurrentSignature(importer), "現行の形式・品質の署名は変わる");

            importer.SetPlatformTextureSettings(original);
            importer.SaveAndReimport();

            Assert.AreEqual(fingerprint, CacheFingerprint.ComputeSettingsSignature(importer), "復元しても入力指紋は変わらない");
            Assert.AreEqual(current, CacheFingerprint.ComputeCurrentSignature(importer), "復元すると現行の署名も元に戻る");
        }

        [Test]
        public void ChangingEffectiveAndroidSetting_ChangesFingerprint()
        {
            TextureImporter importer = CopyTexture("Color_NoMip_256");
            string fingerprint = CacheFingerprint.ComputeSettingsSignature(importer);

            // override 無しの素材では Default の値が Android で効いているので、Default の最大サイズを変えると入力指紋が変わる。
            TextureImporterPlatformSettings defaults = importer.GetDefaultPlatformTextureSettings();
            defaults.maxTextureSize = defaults.maxTextureSize == 128 ? 64 : 128;
            importer.SetPlatformTextureSettings(defaults);
            importer.SaveAndReimport();

            Assert.AreNotEqual(fingerprint, CacheFingerprint.ComputeSettingsSignature(importer));
        }

        [Test]
        public void ChangingIneffectiveAndroidEntry_DoesNotChangeFingerprint()
        {
            // override 無しの Android エントリに残っている値は効いていないので、入力指紋に影響しない。
            TextureImporter importer = CopyTexture("Color_NoMip_256");
            string fingerprint = CacheFingerprint.ComputeSettingsSignature(importer);
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings(AndroidPlatform);
            Assert.IsFalse(android.overridden, "テスト画像の前提: Android の override は無し");
            android.maxTextureSize = android.maxTextureSize == 128 ? 64 : 128;
            importer.SetPlatformTextureSettings(android);
            importer.SaveAndReimport();

            Assert.AreEqual(fingerprint, CacheFingerprint.ComputeSettingsSignature(importer));
        }

        private static TextureImporter CopyTexture(string source)
        {
            string from = $"{TestTextureGenerator.OutputFolder}/{source}.png";
            string path = $"{WorkFolder}/{source}.png";
            Assert.IsTrue(AssetDatabase.CopyAsset(from, path), "テスト画像を複製できること: " + path);
            return (TextureImporter)AssetImporter.GetAtPath(path);
        }
    }
}
