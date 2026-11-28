using System.IO;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;

namespace AstcOptimizerDev.Tests
{
    /// <summary>起動時の古い一時作業領域の清掃（仕様第10.5節: 所有マーカーのあるフォルダだけを削除する）。</summary>
    public class WorkspaceCleanupTests
    {
        private const string UnownedFolderName = "NotOwnedByOptimizer";
        private const string UnownedFolder = TextureTargetScope.ToolTemporaryRoot + "/" + UnownedFolderName;

        [TearDown]
        public void TearDown()
        {
            // テストで作ったマーカー無しフォルダを片付ける（ルートが空になれば清掃で消える）。
            AssetDatabase.DeleteAsset(UnownedFolder);
            TemporaryTextureWorkspace.CleanupStaleSessions();
        }

        [Test]
        public void CleanupStaleSessions_DeletesOnlyOwnedSessions()
        {
            // Dispose しない作業領域 = domain reload などで残った作業領域とみなす。
            TemporaryTextureWorkspace stale = TemporaryTextureWorkspace.Create();
            string staleFolder = stale.SessionFolder;
            AssetDatabase.CreateFolder(TextureTargetScope.ToolTemporaryRoot, UnownedFolderName);

            int deleted = TemporaryTextureWorkspace.CleanupStaleSessions();

            Assert.AreEqual(1, deleted);
            Assert.IsFalse(AssetDatabase.IsValidFolder(staleFolder), "マーカーのあるセッションは削除する。");
            Assert.IsTrue(AssetDatabase.IsValidFolder(UnownedFolder), "マーカーの無いフォルダは削除しない。");
            Assert.IsTrue(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot), "空でないルートは残す。");
        }

        [Test]
        public void CleanupStaleSessions_RemovesEmptyRoot()
        {
            TemporaryTextureWorkspace.Create();

            TemporaryTextureWorkspace.CleanupStaleSessions();

            Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot));
            Assert.IsFalse(Directory.Exists(TextureTargetScope.ToolTemporaryRoot));
        }

        [Test]
        public void CleanupStaleSessions_WithoutRoot_ReturnsZero()
        {
            Assert.AreEqual(0, TemporaryTextureWorkspace.CleanupStaleSessions());
        }
    }
}
