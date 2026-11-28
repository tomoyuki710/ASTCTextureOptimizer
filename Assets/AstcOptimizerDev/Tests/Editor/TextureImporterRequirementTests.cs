using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace AstcOptimizerDev.Tests
{
    /// <summary>
    /// Import 設定（TextureImporter）を持たない Texture2D（スクリプトで作った .asset など）を解析の対象にしないこと。
    /// "t:Texture2D" の検索はこうした素材も返すため、集めるときに除く。
    /// </summary>
    public class TextureImporterRequirementTests
    {
        private const string Folder = "Assets/AstcOptimizerDev/TempImporterRequirement";
        private const string ImagePath = Folder + "/Image.png";
        private const string ScriptedPath = Folder + "/Scripted.asset";

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            TestTextureGenerator.GenerateAll();
            AssetDatabase.DeleteAsset(Folder);
            AssetDatabase.CreateFolder("Assets/AstcOptimizerDev", "TempImporterRequirement");
            Assert.IsTrue(AssetDatabase.CopyAsset(TestTextureGenerator.OutputFolder + "/Solid_64.png", ImagePath));

            Texture2D scripted = new Texture2D(16, 16, TextureFormat.RGBA32, false);
            AssetDatabase.CreateAsset(scripted, ScriptedPath);
            AssetDatabase.SaveAssets();
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void HasTextureImporter_ImageIsTrue_ScriptedAssetIsFalse()
        {
            Assert.IsTrue(TextureTargetScope.HasTextureImporter(ImagePath));
            Assert.IsFalse(TextureTargetScope.HasTextureImporter(ScriptedPath));
        }

        [Test]
        public void FolderSelection_SkipsScriptedTexture_WithoutCountingAsExcluded()
        {
            Assert.AreEqual(typeof(Texture2D), AssetDatabase.GetMainAssetTypeAtPath(ScriptedPath), "前提: .asset の中身は Texture2D");

            CollectedTargets targets = TextureSelectionCollector.FromSelection(new[] { AssetDatabase.AssetPathToGUID(Folder) });

            Assert.AreEqual(1, targets.Guids.Count, "画像ファイルだけを集める");
            Assert.AreEqual(ImagePath, AssetDatabase.GUIDToAssetPath(targets.Guids[0]));
            Assert.AreEqual(0, targets.Excluded.Count, "フォルダの中の .asset は、もともと探す対象ではないので除外に数えない");
        }

        [Test]
        public void DirectSelection_OfScriptedTexture_IsExcludedWithReason()
        {
            CollectedTargets targets = TextureSelectionCollector.FromSelection(new[] { AssetDatabase.AssetPathToGUID(ScriptedPath) });

            Assert.AreEqual(0, targets.Guids.Count);
            Assert.AreEqual(1, targets.Excluded.Count);
            StringAssert.Contains("Import 設定を持つ画像ファイルではない", targets.Excluded[0]);
        }
    }
}
