using System.IO;
using System.Text.RegularExpressions;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace AstcOptimizerDev.Tests
{
    /// <summary>復元の記録（manifest）の保存・読み込み（Editor を再起動しても読めること＝新しいストアで読めること）。</summary>
    public class ApplyManifestStoreTests
    {
        private const string Guid = "0123456789abcdef0123456789abcdef";
        private const string OtherGuid = "ab0123456789abcdef0123456789abcd";

        private string _root;
        private ApplyManifestStore _store;

        [SetUp]
        public void SetUp()
        {
            _root = Path.Combine(Path.GetTempPath(), "AstcManifestTests_" + System.Guid.NewGuid().ToString("N"));
            _store = new ApplyManifestStore(_root);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, true);
            }
        }

        [Test]
        public void SaveThenLoad_WithNewStore_RoundTrips()
        {
            _store.Save(CreateManifest(Guid));

            ApplyManifestStore reopened = new ApplyManifestStore(_root);
            Assert.IsTrue(reopened.TryLoad(Guid, out ApplyManifest loaded));
            Assert.AreEqual("Assets/Textures/A.png", loaded.assetPathAtApply);
            Assert.IsTrue(loaded.hadAndroidEntry);
            Assert.AreEqual("{\"m_Name\":\"Android\"}", loaded.originalAndroidJson);
            Assert.AreEqual("ASTC_8x8", loaded.appliedFormat);
            Assert.AreEqual(100, loaded.appliedQuality);
            Assert.IsTrue(reopened.Exists(Guid));
        }

        [Test]
        public void Missing_ReturnsFalse_WithoutWarning()
        {
            Assert.IsFalse(_store.TryLoad(Guid, out ApplyManifest manifest));
            Assert.IsNull(manifest);
            Assert.IsFalse(_store.Exists(Guid));
        }

        [Test]
        public void Corrupted_ReturnsFalse_WithWarning()
        {
            Directory.CreateDirectory(_root);
            File.WriteAllText(_store.GetFilePath(Guid), "{ broken");
            LogAssert.Expect(LogType.Warning, new Regex("復元の記録"));

            Assert.IsFalse(_store.TryLoad(Guid, out _));
        }

        [Test]
        public void GetGuids_ListsSavedManifests_AndDeleteRemoves()
        {
            _store.Save(CreateManifest(Guid));
            _store.Save(CreateManifest(OtherGuid));
            Directory.CreateDirectory(_root);
            File.WriteAllText(Path.Combine(_root, "readme.txt"), "not a manifest");

            CollectionAssert.AreEqual(new[] { Guid, OtherGuid }, _store.GetGuids());

            _store.Delete(Guid);
            CollectionAssert.AreEqual(new[] { OtherGuid }, _store.GetGuids());
            Assert.IsFalse(_store.Exists(Guid));
        }

        [Test]
        public void InvalidGuid_IsRejected()
        {
            Assert.Throws<System.ArgumentException>(() => _store.GetFilePath("../evil"));
            Assert.IsFalse(_store.TryLoad("../evil", out _));
            Assert.IsFalse(_store.Exists("../evil"));
        }

        private static ApplyManifest CreateManifest(string guid)
        {
            return new ApplyManifest
            {
                guid = guid,
                assetPathAtApply = "Assets/Textures/A.png",
                originalMetaSha256 = "meta",
                originalSourceSha256 = "source",
                hadAndroidEntry = true,
                originalAndroidJson = "{\"m_Name\":\"Android\"}",
                originalFormat = "ASTC_6x6",
                appliedFormat = "ASTC_8x8",
                appliedQuality = 100,
                appliedMetaSha256 = "applied",
            };
        }
    }
}
