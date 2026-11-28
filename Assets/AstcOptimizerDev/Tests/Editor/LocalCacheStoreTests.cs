using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.TestTools;

namespace AstcOptimizerDev.Tests
{
    public class LocalCacheStoreTests
    {
        private const string Guid = "0123456789abcdef0123456789abcdef";

        private string _rootDirectory;
        private LocalCacheStore _store;

        [SetUp]
        public void SetUp()
        {
            _rootDirectory = Path.Combine(Path.GetTempPath(), "AstcCacheStoreTests_" + System.Guid.NewGuid().ToString("N"));
            _store = new LocalCacheStore(_rootDirectory);
        }

        [TearDown]
        public void TearDown()
        {
            if (Directory.Exists(_rootDirectory))
            {
                Directory.Delete(_rootDirectory, true);
            }
        }

        [Test]
        public void GetFilePath_UsesGuidPrefixFolder()
        {
            string expected = Path.Combine(_store.RootDirectory, "01", Guid + ".json");
            Assert.AreEqual(expected, _store.GetFilePath(Guid));
        }

        [TestCase(null)]
        [TestCase("")]
        [TestCase("0123456789ABCDEF0123456789ABCDEF")]
        [TestCase("../23456789abcdef0123456789abcdef")]
        [TestCase("0123456789abcdef")]
        public void GetFilePath_RejectsInvalidGuid(string guid)
        {
            Assert.Throws<System.ArgumentException>(() => _store.GetFilePath(guid));
        }

        [Test]
        public void TryLoad_MissingFile_ReturnsMissing()
        {
            Assert.IsFalse(_store.TryLoad(Guid, out CacheFile file, out CacheLoadStatus status));
            Assert.IsNull(file);
            Assert.AreEqual(CacheLoadStatus.Missing, status);
        }

        [Test]
        public void SaveThenLoad_RoundTripsValues()
        {
            _store.Save(CreateFile());

            Assert.IsTrue(_store.TryLoad(Guid, out CacheFile loaded, out CacheLoadStatus status));
            Assert.AreEqual(CacheLoadStatus.Loaded, status);
            Assert.AreEqual(Guid, loaded.guid);
            Assert.AreEqual(1, loaded.sources.Count);

            CacheSource source = loaded.sources[0];
            Assert.AreEqual("fp-1", source.sourceFingerprint);
            Assert.AreEqual("ASTC_6x6", source.currentFormat);
            Assert.AreEqual(512, source.width);
            Assert.AreEqual(1, source.candidates.Count);

            CacheColorMip mip = source.candidates[0].colorMips[0];
            Assert.AreEqual(1.0 / 3.0, mip.meanDeltaE, "double は丸めずに往復すること。");
            Assert.AreEqual(0.123456789012345, mip.p95DeltaE);
            Assert.IsTrue(mip.hasSsim);
            Assert.AreEqual(0.987654321, mip.ssim);
        }

        [Test]
        public void Save_OverwritesExistingFile_AndLeavesNoTemporaryFiles()
        {
            _store.Save(CreateFile());

            CacheFile updated = CreateFile();
            updated.sources[0].sourceFingerprint = "fp-2";
            _store.Save(updated);

            Assert.IsTrue(_store.TryLoad(Guid, out CacheFile loaded, out _));
            Assert.AreEqual("fp-2", loaded.sources[0].sourceFingerprint);

            string folder = Path.GetDirectoryName(_store.GetFilePath(Guid));
            CollectionAssert.AreEqual(new[] { Guid + ".json" }, Directory.GetFiles(folder).Select(Path.GetFileName).ToArray());
        }

        [Test]
        public void TryLoad_BrokenJson_ReturnsCorrupted()
        {
            WriteRaw(Guid, "{ this is not json");
            LogAssert.Expect(LogType.Warning, new Regex("未解析として扱います"));

            Assert.IsFalse(_store.TryLoad(Guid, out CacheFile file, out CacheLoadStatus status));
            Assert.IsNull(file);
            Assert.AreEqual(CacheLoadStatus.Corrupted, status);
        }

        [Test]
        public void TryLoad_EmptyFile_ReturnsCorrupted()
        {
            WriteRaw(Guid, string.Empty);
            LogAssert.Expect(LogType.Warning, new Regex("未解析として扱います"));

            Assert.IsFalse(_store.TryLoad(Guid, out _, out CacheLoadStatus status));
            Assert.AreEqual(CacheLoadStatus.Corrupted, status);
        }

        [Test]
        public void TryLoad_GuidMismatch_ReturnsCorrupted()
        {
            CacheFile other = CreateFile();
            other.guid = "fedcba9876543210fedcba9876543210";
            WriteRaw(Guid, JsonUtility.ToJson(other));
            LogAssert.Expect(LogType.Warning, new Regex("未解析として扱います"));

            Assert.IsFalse(_store.TryLoad(Guid, out _, out CacheLoadStatus status));
            Assert.AreEqual(CacheLoadStatus.Corrupted, status);
        }

        [Test]
        public void TryLoad_OtherSchemaVersion_ReturnsSchemaMismatch()
        {
            CacheFile old = CreateFile();
            old.schemaVersion = CacheFile.CurrentSchemaVersion + 1;
            WriteRaw(Guid, JsonUtility.ToJson(old));

            Assert.IsFalse(_store.TryLoad(Guid, out _, out CacheLoadStatus status));
            Assert.AreEqual(CacheLoadStatus.SchemaMismatch, status);
        }

        [Test]
        public void TryLoad_CorruptedFile_DoesNotAffectOtherGuid()
        {
            const string otherGuid = "fedcba9876543210fedcba9876543210";
            CacheFile other = CreateFile();
            other.guid = otherGuid;
            _store.Save(other);
            WriteRaw(Guid, "broken");
            LogAssert.Expect(LogType.Warning, new Regex("未解析として扱います"));

            Assert.IsFalse(_store.TryLoad(Guid, out _, out _));
            Assert.IsTrue(_store.TryLoad(otherGuid, out CacheFile loaded, out CacheLoadStatus status));
            Assert.AreEqual(CacheLoadStatus.Loaded, status);
            Assert.AreEqual(otherGuid, loaded.guid);
        }

        private void WriteRaw(string guid, string text)
        {
            string path = _store.GetFilePath(guid);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
        }

        private const string OtherGuid = "ab0123456789abcdef0123456789abcd";

        [Test]
        public void GetStatistics_WithoutRoot_ReturnsZero()
        {
            CacheStatistics statistics = _store.GetStatistics();
            Assert.AreEqual(0, statistics.FileCount);
            Assert.AreEqual(0, statistics.TotalBytes);
        }

        [Test]
        public void GetStatistics_CountsOnlyCacheFiles()
        {
            _store.Save(CreateFile());
            _store.Save(CreateFile(OtherGuid));
            WriteFile(_store.GetFilePath(Guid) + ".leftover.tmp", "partial");
            WriteFile(Path.Combine(_rootDirectory, "readme.txt"), "not a cache file");

            CacheStatistics statistics = _store.GetStatistics();

            Assert.AreEqual(2, statistics.FileCount, "書き込み途中の一時ファイルや無関係のファイルは数えない");
            long expected = new FileInfo(_store.GetFilePath(Guid)).Length + new FileInfo(_store.GetFilePath(OtherGuid)).Length;
            Assert.AreEqual(expected, statistics.TotalBytes);
        }

        [Test]
        public void DeleteAll_RemovesCacheFilesAndTemporaryFiles_KeepsOthers()
        {
            _store.Save(CreateFile());
            _store.Save(CreateFile(OtherGuid));
            string temporary = _store.GetFilePath(Guid) + ".leftover.tmp";
            WriteFile(temporary, "partial");
            string unrelatedFile = Path.Combine(_rootDirectory, "readme.txt");
            WriteFile(unrelatedFile, "not a cache file");
            string unrelatedFolderFile = Path.Combine(_rootDirectory, "Other", "keep.json");
            WriteFile(unrelatedFolderFile, "{}");

            int deleted = _store.DeleteAll();

            Assert.AreEqual(2, deleted);
            Assert.IsFalse(File.Exists(_store.GetFilePath(Guid)));
            Assert.IsFalse(File.Exists(_store.GetFilePath(OtherGuid)));
            Assert.IsFalse(File.Exists(temporary), "書き込み途中の一時ファイルも消す");
            Assert.IsFalse(Directory.Exists(Path.GetDirectoryName(_store.GetFilePath(Guid))), "空になった 2 桁のフォルダは片付ける");
            Assert.IsTrue(File.Exists(unrelatedFile), "キャッシュの形をしていないファイルは消さない");
            Assert.IsTrue(File.Exists(unrelatedFolderFile), "キャッシュの形をしていないフォルダの中は消さない");
            Assert.AreEqual(0, _store.GetStatistics().FileCount);
        }

        [Test]
        public void DeleteAll_RemovesEmptyRoot_AndToleratesMissingRoot()
        {
            _store.Save(CreateFile());

            Assert.AreEqual(1, _store.DeleteAll());
            Assert.IsFalse(Directory.Exists(_rootDirectory), "空になったルートは片付ける");
            Assert.AreEqual(0, _store.DeleteAll(), "ルートが無くても例外にしない");
        }

        private static void WriteFile(string path, string text)
        {
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, text);
        }

        private static CacheFile CreateFile(string guid = Guid)
        {
            CacheFile file = new CacheFile { guid = guid };
            CacheSource source = new CacheSource
            {
                sourceFingerprint = "fp-1",
                currentFormat = "ASTC_6x6",
                currentQuality = 50,
                isCurrentAstc = true,
                width = 512,
                height = 256,
                mipCount = 1,
                usage = "Color",
            };
            CacheCandidate candidate = new CacheCandidate { format = "ASTC_8x8", quality = 50, payloadBytes = 4096, usage = "Color" };
            candidate.colorMips.Add(new CacheColorMip
            {
                mipLevel = 0,
                width = 512,
                height = 256,
                meanDeltaE = 1.0 / 3.0,
                p95DeltaE = 0.123456789012345,
                hasSsim = true,
                ssim = 0.987654321,
            });
            source.candidates.Add(candidate);
            file.sources.Add(source);
            return file;
        }
    }
}
