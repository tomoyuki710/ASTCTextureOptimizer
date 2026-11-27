using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;

namespace AstcOptimizerDev.Tests
{
    public class TextureSelectionCollectorTests
    {
        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            TestTextureGenerator.GenerateAll();
        }

        [Test]
        public void PackagesOnlySelection_IsZero()
        {
            string packageFolder = AssetDatabase.AssetPathToGUID("Packages/com.tn.astc-texture-optimizer");
            string packageFile = AssetDatabase.AssetPathToGUID("Packages/com.tn.astc-texture-optimizer/package.json");
            CollectedTargets targets = TextureSelectionCollector.FromSelection(new[] { packageFolder, packageFile });
            Assert.AreEqual(0, targets.Guids.Count, "Packages だけを選択した場合は 0 件（Assets 全体に切り替えない）");
            Assert.AreEqual(2, targets.Excluded.Count);
        }

        [Test]
        public void FolderAndFileSelection_CollectsAssetsTexturesOnce()
        {
            string folder = AssetDatabase.AssetPathToGUID(TestTextureGenerator.OutputFolder);
            string file = AssetDatabase.AssetPathToGUID(TestTextureGenerator.OutputFolder + "/Color_Main_512.png");
            string packageFolder = AssetDatabase.AssetPathToGUID("Packages/com.tn.astc-texture-optimizer");
            CollectedTargets targets = TextureSelectionCollector.FromSelection(new[] { folder, file, packageFolder });

            Assert.AreEqual(System.Linq.Enumerable.Count(TestTextureGenerator.GetAllAssetPaths()), targets.Guids.Count, "フォルダ配下の全テスト画像（重複なし）");
            Assert.AreEqual(1, targets.Excluded.Count, "混在選択では Assets の適格素材のみ");
            foreach (string guid in targets.Guids)
            {
                StringAssert.StartsWith("Assets/", AssetDatabase.GUIDToAssetPath(guid));
            }
        }

        [Test]
        public void NonTextureAsset_IsExcluded()
        {
            string script = AssetDatabase.AssetPathToGUID("Assets/AstcOptimizerDev/Editor/TestTextureGenerator.cs");
            CollectedTargets targets = TextureSelectionCollector.FromSelection(new[] { script });
            Assert.AreEqual(0, targets.Guids.Count);
            Assert.AreEqual(1, targets.Excluded.Count);
        }
    }
}
