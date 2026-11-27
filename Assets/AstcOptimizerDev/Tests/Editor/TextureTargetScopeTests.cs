using AstcTextureOptimizer.Editor;
using NUnit.Framework;

namespace AstcOptimizerDev.Tests
{
    public class TextureTargetScopeTests
    {
        [TestCase("Assets/Textures/Rock.png")]
        [TestCase("Assets/a.png")]
        [TestCase("Assets/Deep/Nested/Folder/Tex.tga")]
        [TestCase("Assets/__AstcOptimizerTempLike/Tex.png")]
        public void Syntax_AcceptsAssetsFiles(string path)
        {
            Assert.IsTrue(TextureTargetScope.CheckAssetPathSyntax(path).IsInScope, path);
        }

        [TestCase(null, ScopeRejectReason.EmptyPath)]
        [TestCase("", ScopeRejectReason.EmptyPath)]
        [TestCase("Assets", ScopeRejectReason.AssetsRootItself)]
        [TestCase("Packages/com.example/Tex.png", ScopeRejectReason.OutsideAssets)]
        [TestCase("Library/PackageCache/com.unity.foo/Tex.png", ScopeRejectReason.OutsideAssets)]
        [TestCase("ProjectSettings/Tex.png", ScopeRejectReason.OutsideAssets)]
        [TestCase("AssetsBackup/Tex.png", ScopeRejectReason.OutsideAssets)]
        [TestCase("assets/Tex.png", ScopeRejectReason.OutsideAssets)]
        [TestCase("Assets/../Packages/Tex.png", ScopeRejectReason.RelativeSegment)]
        [TestCase("Assets/./Tex.png", ScopeRejectReason.RelativeSegment)]
        [TestCase("Assets//Tex.png", ScopeRejectReason.EmptySegment)]
        [TestCase("Assets/Folder/", ScopeRejectReason.EmptySegment)]
        [TestCase("Assets\\Tex.png", ScopeRejectReason.BackslashSeparator)]
        [TestCase("C:/Project/Assets/Tex.png", ScopeRejectReason.AbsolutePath)]
        [TestCase("/Assets/Tex.png", ScopeRejectReason.AbsolutePath)]
        [TestCase("Assets/Tex?.png", ScopeRejectReason.InvalidCharacters)]
        [TestCase("Assets/__AstcOptimizerTemp/session/Tex.png", ScopeRejectReason.ToolTemporaryFolder)]
        [TestCase("Assets/__astcoptimizertemp/session/Tex.png", ScopeRejectReason.ToolTemporaryFolder)]
        [TestCase("Assets/__AstcOptimizerTemp", ScopeRejectReason.ToolTemporaryFolder)]
        public void Syntax_RejectsOutOfScope(string path, ScopeRejectReason expected)
        {
            ScopeCheckResult result = TextureTargetScope.CheckAssetPathSyntax(path);
            Assert.IsFalse(result.IsInScope, path);
            Assert.AreEqual(expected, result.Reason, path);
        }

        [Test]
        public void ResolveGuid_UnknownGuid_IsRejected()
        {
            Assert.AreEqual(ScopeRejectReason.UnknownGuid, TextureTargetScope.ResolveGuid("00000000000000000000000000000000").Reason);
            Assert.AreEqual(ScopeRejectReason.UnknownGuid, TextureTargetScope.ResolveGuid(null).Reason);
        }

        [Test]
        public void FindTextureGuids_PackagesOnlySelection_ReturnsZero()
        {
            // Packages だけを選択した場合は 0 件（Assets 全体へ暗黙に切り替えない）。
            Assert.AreEqual(0, TextureTargetScope.FindTextureGuids(new[] { "Packages/com.unity.render-pipelines.universal" }).Count);
            Assert.AreEqual(0, TextureTargetScope.FindTextureGuids(new[] { "Packages" }).Count);
        }

        [Test]
        public void FindTextureGuidsInAssets_AllResultsAreInScope()
        {
            foreach (string guid in TextureTargetScope.FindTextureGuidsInAssets())
            {
                ScopeCheckResult result = TextureTargetScope.ResolveGuid(guid);
                Assert.IsTrue(result.IsInScope, result.Path);
                StringAssert.StartsWith("Assets/", result.Path);
            }
        }
    }
}
