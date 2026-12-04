using System.IO;
using System.Linq;
using System.Security.Cryptography;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace AstcOptimizerDev.Tests
{
    public class TexturePreviewProviderTests
    {
        private const string TexturePath = TestTextureGenerator.OutputFolder + "/Color_Main_512.png";

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            if (!AndroidEnvironmentValidator.Validate().CanAnalyze)
            {
                Assert.Ignore("Android 解析環境ではないため省略");
            }

            TestTextureGenerator.GenerateAll();
        }

        [Test]
        public void LoadAndDecode_OnlyOnceEach_AndSourceUnchanged()
        {
            string fileHash = FileSha256(TexturePath);
            string metaHash = FileSha256(TexturePath + ".meta");
            PreviewTarget reference = new PreviewTarget(PreviewSource.Reference);
            PreviewTarget candidate = new PreviewTarget(PreviewSource.Candidate, new CompressionCandidate(AstcBlockFormat.Astc8x8, CompressorQuality.Best));

            using (TexturePreviewProvider provider = new TexturePreviewProvider(AssetDatabase.AssetPathToGUID(TexturePath)))
            {
                PreviewImage referenceImage = provider.Load(reference);
                PreviewImage candidateImage = provider.Load(candidate);
                Assert.AreEqual(2, provider.Counters.ImportCount);
                Assert.AreEqual(TextureFormat.RGBA32, referenceImage.Format);
                Assert.AreEqual(TextureFormat.ASTC_8x8, candidateImage.Format);
                Assert.AreEqual(512, candidateImage.Width, "フル解像度（実効 mip 0）");

                provider.GetMip(referenceImage, 0);
                provider.GetMip(candidateImage, 0);
                provider.GetMip(candidateImage, 3);
                Assert.AreEqual(3, provider.Counters.DecodeCount);

                // 準備後の操作（同じ対象・mip の再取得）では、インポート・復号・指標計算が発生しない。
                int before = provider.Counters.Total;
                for (int i = 0; i < 10; i++)
                {
                    provider.Load(reference);
                    provider.Load(candidate);
                    provider.GetMip(referenceImage, 0);
                    provider.GetMip(candidateImage, 0);
                }

                Assert.AreEqual(before, provider.Counters.Total);

                provider.Retain(candidate);
                Assert.IsFalse(provider.IsLoaded(reference), "保持対象以外は解放される");
                Assert.IsTrue(provider.IsLoaded(candidate));
            }

            Assert.AreEqual(fileHash, FileSha256(TexturePath), "元画像は不変");
            Assert.AreEqual(metaHash, FileSha256(TexturePath + ".meta"), "元 .meta は不変");
            Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot), "一時フォルダは残らない");
        }

        [Test]
        public void DecodedCandidate_MatchesAnalysisDecodePath()
        {
            CompressionCandidate candidate = new CompressionCandidate(AstcBlockFormat.Astc6x6, CompressorQuality.Best);
            string guid = AssetDatabase.AssetPathToGUID(TexturePath);
            DecodedMip fromProvider;
            using (TexturePreviewProvider provider = new TexturePreviewProvider(guid))
            {
                PreviewImage image = provider.Load(new PreviewTarget(PreviewSource.Candidate, candidate));
                fromProvider = provider.GetMip(image, 2);
            }

            DecodedMip fromAnalysis;
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, AndroidImportSnapshot.Capture(guid));
                fromAnalysis = TextureDecodeBackend.DecodeMipViaGpu(((Texture2D)backend.ImportCandidate(candidate).Texture), 2);
            }

            CollectionAssert.AreEqual(fromAnalysis.Rgba32, fromProvider.Rgba32, "比較ビューは解析と同じ実復号データを表示する");
        }

        [Test]
        public void DisplayTextures_AreReleased()
        {
            DecodedMip mip = TestImages.Create(64, 32, (x, y) => ((byte)x, (byte)y, 100, (byte)(x * 4)));
            PreviewTexture rgb = PreviewTextureBuilder.BuildDisplay(mip, true, PreviewChannel.Rgb, PreviewBackground.Checker, PreviewFilter.Point);
            PreviewTexture alpha = PreviewTextureBuilder.BuildDisplay(mip, true, PreviewChannel.Alpha, PreviewBackground.Checker, PreviewFilter.Bilinear);
            PreviewTexture heatmap = PreviewTextureBuilder.BuildHeatmap(mip, mip, PreviewFilter.Point);

            Assert.AreEqual(1, rgb.Tiles.Count, "上限以下の画像は 1 枚のまま");
            Assert.AreEqual(64, rgb.Tiles[0].Texture.width, "事前リサイズしない");
            Assert.AreEqual(1, rgb.Tiles[0].Texture.mipmapCount, "表示用テクスチャは mip なし");
            Assert.AreEqual(FilterMode.Point, rgb.Tiles[0].Texture.filterMode);
            Assert.AreEqual(FilterMode.Bilinear, alpha.Tiles[0].Texture.filterMode);
            Assert.AreEqual(Color.black, heatmap.Tiles[0].Texture.GetPixel(10, 10), "同一画像の差分は 0（黒）");

            rgb.Destroy();
            alpha.Destroy();
            heatmap.Destroy();
            int remaining = Resources.FindObjectsOfTypeAll<Texture2D>().Count(t => t.name == "AstcOptimizerPreview");
            Assert.AreEqual(0, remaining, "表示用テクスチャが残らない");
        }

        [Test]
        public void RgbDisplay_UsesBackground_OnlyForColorWithAlpha()
        {
            // 透明（A=0）で RGB が (200, 100, 50) の画素だけの画像。
            DecodedMip mip = TestImages.Create(4, 4, (x, y) => (200, 100, 50, 0));
            Assert.IsTrue(PreviewTextureBuilder.UsesBackground(TextureUsage.ColorWithAlpha));
            Assert.IsFalse(PreviewTextureBuilder.UsesBackground(TextureUsage.Color));
            Assert.IsFalse(PreviewTextureBuilder.UsesBackground(TextureUsage.NormalMap));
            Assert.IsFalse(PreviewTextureBuilder.UsesBackground(TextureUsage.LinearData));

            PreviewTexture withAlpha = PreviewTextureBuilder.BuildDisplay(mip, false, PreviewChannel.Rgb, PreviewBackground.Black, PreviewFilter.Point, TextureUsage.ColorWithAlpha);
            PreviewTexture data = PreviewTextureBuilder.BuildDisplay(mip, false, PreviewChannel.Rgb, PreviewBackground.Black, PreviewFilter.Point, TextureUsage.LinearData);

            Assert.AreEqual(new Color32(0, 0, 0, 255), withAlpha.Tiles[0].Texture.GetPixels32()[0], "アルファ付きの色は、透明な部分に背景（黒）が見える");
            Assert.AreEqual(new Color32(200, 100, 50, 255), data.Tiles[0].Texture.GetPixels32()[0], "データ用テクスチャは、アルファを使わずに RGB をそのまま表示する");

            withAlpha.Destroy();
            data.Destroy();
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
