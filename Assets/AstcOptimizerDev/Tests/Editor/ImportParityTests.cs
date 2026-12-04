using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;

namespace AstcOptimizerDev.Tests
{
    /// <summary>
    /// 実際の Android TextureImporter による圧縮結果の取得・検証（仕様第5章、第12章の統合テスト）。
    /// Active build target が Android でない環境では Ignore する。
    /// </summary>
    public class ImportParityTests
    {
        private const string MainTexturePath = TestTextureGenerator.OutputFolder + "/Color_Main_512.png";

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

        [Test]
        public void AllCandidates_ProduceRequestedFormatAndExactPayload()
        {
            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(AssetDatabase.AssetPathToGUID(MainTexturePath));
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot);
                ImportedTexture reference = backend.ImportReference();
                int referenceWidth = reference.Width;
                int referenceHeight = reference.Height;
                int referenceMipCount = reference.MipCount;
                bool referenceIsSrgb = reference.IsSrgb;

                foreach (AstcBlockFormat format in AstcBlockFormat.All)
                {
                    foreach (CompressorQuality quality in new[] { CompressorQuality.Fast, CompressorQuality.Normal, CompressorQuality.Best })
                    {
                        CompressionCandidate candidate = new CompressionCandidate(format, quality);
                        ImportedTexture imported = backend.ImportCandidate(candidate);
                        Assert.AreEqual(format.TextureFormat, imported.Format, candidate.Name);
                        Assert.AreEqual(referenceWidth, imported.Width, candidate.Name);
                        Assert.AreEqual(referenceHeight, imported.Height, candidate.Name);
                        Assert.AreEqual(referenceMipCount, imported.MipCount, candidate.Name);
                        Assert.AreEqual(referenceIsSrgb, imported.IsSrgb, candidate.Name);
                        long expected = AstcMemoryEstimator.CalculateTotalBytes(imported.Width, imported.Height, imported.MipCount, format);
                        Assert.AreEqual(expected, imported.TotalBytes, candidate.Name);
                    }
                }
            }
        }

        [Test]
        public void RawHash_IsComputedOnlyWhenEnabled()
        {
            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(AssetDatabase.AssetPathToGUID(MainTexturePath));
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot);
                CompressionCandidate candidate = new CompressionCandidate(AstcBlockFormat.Astc6x6, CompressorQuality.Normal);

                // 既定では計算しない（解析では使わないため）。バイト数は、どちらの場合も同じ値が入る。
                ImportedTexture withoutHash = backend.ImportCandidate(candidate);
                Assert.IsNull(withoutHash.RawSha256);
                long expectedBytes = AstcMemoryEstimator.CalculateTotalBytes(withoutHash.Width, withoutHash.Height, withoutHash.MipCount, candidate.Format);
                Assert.AreEqual(expectedBytes, withoutHash.TotalBytes);
                List<long> bytesWithoutHash = new List<long>(withoutHash.MipByteCounts);

                backend.IsRawHashEnabled = true;
                ImportedTexture withHash = backend.ImportCandidate(candidate);
                Assert.IsNotNull(withHash.RawSha256);
                Assert.AreEqual(64, withHash.RawSha256.Length);
                CollectionAssert.AreEqual(bytesWithoutHash, withHash.MipByteCounts);
            }
        }

        [Test]
        public void CurrentImport_EqualsExplicitCandidateWithEffectiveSettings()
        {
            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(AssetDatabase.AssetPathToGUID(MainTexturePath));
            Assert.IsTrue(AstcBlockFormat.TryFromImporterFormat(snapshot.EffectiveFormat, out AstcBlockFormat effectiveFormat), "実効形式が ASTC LDR ではない");

            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot) { IsRawHashEnabled = true };
                string currentHash = backend.ImportCurrent().RawSha256;
                CompressionCandidate equivalent = new CompressionCandidate(effectiveFormat, (CompressorQuality)snapshot.EffectiveCompressionQuality);
                string candidateHash = backend.ImportCandidate(equivalent).RawSha256;
                Assert.AreEqual(currentHash, candidateHash);
            }
        }

        [Test]
        public void ReferenceGpuReadback_IsExact()
        {
            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(AssetDatabase.AssetPathToGUID(MainTexturePath));
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot);
                ImportedTexture reference = backend.ImportReference();
                for (int mip = 0; mip < reference.MipCount; mip++)
                {
                    DecodedMip raw = TextureDecodeBackend.ReadUncompressedMip(((UnityEngine.Texture2D)reference.Texture), mip);
                    DecodedMip gpu = TextureDecodeBackend.DecodeMipViaGpu(((UnityEngine.Texture2D)reference.Texture), mip);
                    CollectionAssert.AreEqual(raw.Rgba32, gpu.Rgba32, $"mip {mip}");
                }
            }
        }

        [Test]
        public void Workspace_IsRemovedAndSourceIsUnchanged()
        {
            string fileHashBefore = FileSha256(MainTexturePath);
            string metaHashBefore = FileSha256(MainTexturePath + ".meta");
            string sessionFolder;

            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(AssetDatabase.AssetPathToGUID(MainTexturePath));
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                sessionFolder = workspace.SessionFolder;
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot);
                Assert.AreNotEqual(snapshot.Guid, AssetDatabase.AssetPathToGUID(backend.WorkingAssetPath), "作業コピーは新しい GUID を持つこと");
                Assert.IsFalse(TextureTargetScope.CheckAssetPath(backend.WorkingAssetPath).IsInScope, "作業コピーは最適化対象外であること");
                backend.ImportCandidate(new CompressionCandidate(AstcBlockFormat.Astc8x8, CompressorQuality.Fast));
            }

            Assert.IsFalse(AssetDatabase.IsValidFolder(sessionFolder), "セッションフォルダが削除されていること");
            Assert.AreEqual(fileHashBefore, FileSha256(MainTexturePath));
            Assert.AreEqual(metaHashBefore, FileSha256(MainTexturePath + ".meta"));
        }

        private static string FileSha256(string path)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return UnityImporterBackend.ToHex(sha.ComputeHash(File.ReadAllBytes(path)));
            }
        }
    }
}
