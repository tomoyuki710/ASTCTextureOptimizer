using System.IO;
using System.Linq;
using System.Threading;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;

namespace AstcOptimizerDev.Tests
{
    /// <summary>
    /// 法線マップとデータ用テクスチャ（Phase 5）の解析の統合テスト。実際の Android インポートを使う。
    /// Active build target が Android でない環境では Ignore する。
    /// </summary>
    public class NormalAndLinearDataAnalysisTests
    {
        private const string ParentFolder = "Assets/AstcOptimizerDev";
        private const string WorkFolderName = "NormalLinearTestTemp";
        private const string WorkFolder = ParentFolder + "/" + WorkFolderName;
        private const string NormalSource = TestTextureGenerator.OutputFolder + "/Normal_256.png";
        private const string MaskSource = TestTextureGenerator.OutputFolder + "/Mask_Linear_256.png";

        private static readonly OptimizationStatus[] JudgedStatuses =
        {
            OptimizationStatus.Recommend, OptimizationStatus.KeepCurrent, OptimizationStatus.ImproveQuality,
        };

        private string _cacheRoot;
        private LocalCacheStore _store;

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

        [SetUp]
        public void SetUp()
        {
            if (!AssetDatabase.IsValidFolder(WorkFolder))
            {
                AssetDatabase.CreateFolder(ParentFolder, WorkFolderName);
            }

            _cacheRoot = Path.Combine(Path.GetTempPath(), "AstcNormalLinearTests_" + System.Guid.NewGuid().ToString("N"));
            _store = new LocalCacheStore(_cacheRoot);
        }

        [TearDown]
        public void TearDown()
        {
            AssetDatabase.DeleteAsset(WorkFolder);
            if (Directory.Exists(_cacheRoot))
            {
                Directory.Delete(_cacheRoot, true);
            }
        }

        [Test]
        public void NormalMap_IsJudgedByAngles_AndCachedForSecondAnalyze()
        {
            string guid = CopyTexture("Normal", NormalSource);
            OptimizationResult first = Analyze(guid);
            CollectionAssert.Contains(JudgedStatuses, first.Status, first.Reason);
            Assert.AreEqual(TextureUsage.NormalMap, first.Usage);
            Assert.AreEqual(first.MipCount, first.BaselineMetrics.NormalMips.Count, "全 mip を測ること。");
            Assert.AreEqual(0, first.BaselineMetrics.ColorMips.Count);
            Assert.AreEqual(0, first.BaselineMetrics.AlphaMips.Count, "法線マップをアルファ付きの色として測らないこと。");

            MipNormalMetrics top = first.BaselineMetrics.NormalMips[0];
            Assert.AreEqual(0, top.InvalidPixelCount);
            Assert.Less(top.MeanAngle, 5.0, "今の設定（ASTC）の法線の角度差は小さいはず（復号の規約が合っていること）。");
            Assert.Greater(first.Counters.CandidateImportCount, 0);

            OptimizationResult second = Analyze(guid);
            AssertNoWork(second);
            Assert.AreEqual(first.Status, second.Status, second.Reason);
            Assert.AreEqual(first.Recommended, second.Recommended);
            Assert.AreEqual(top.P99Angle, second.BaselineMetrics.NormalMips[0].P99Angle);
        }

        [Test]
        public void LinearData_IsJudgedPerChannel_AndRejudgeDoesNoImport()
        {
            string guid = CopyTexture("Mask", MaskSource);
            OptimizationResult first = Analyze(guid);
            CollectionAssert.Contains(JudgedStatuses, first.Status, first.Reason);
            Assert.AreEqual(TextureUsage.LinearData, first.Usage);
            Assert.AreEqual(first.MipCount, first.BaselineMetrics.ChannelMips.Count, "全 mip を測ること。");
            Assert.AreEqual(0, first.BaselineMetrics.AlphaMips.Count, "データ用テクスチャをアルファ付きの色として測らないこと。");

            MipChannelMetrics top = first.BaselineMetrics.ChannelMips[0];
            Assert.AreEqual(4, top.Channels.Count);
            Assert.IsTrue(top.Channels[0].IsBinary, "Mask_Linear_256 の R は二値の Metallic。");

            OptimizationResult rejudged = TextureAnalyzer.Rejudge(guid, CreateSettings(QualityProfile.CreateLoose()), CancellationToken.None);
            AssertNoWork(rejudged);
            CollectionAssert.Contains(JudgedStatuses, rejudged.Status, rejudged.Reason);
            Assert.AreEqual(TextureUsage.LinearData, rejudged.Usage);
        }

        [Test]
        public void NormalMap_RecordsCandidatesWithNormalMetrics()
        {
            string guid = CopyTexture("NormalCandidates", NormalSource);
            OptimizationResult result = Analyze(guid);
            CandidateRecord evaluated = result.Candidates.FirstOrDefault(record => record.Metrics != null && record.Metrics.Status == CandidateEvaluationStatus.Evaluated);
            Assert.IsNotNull(evaluated, result.Reason);
            Assert.AreEqual(result.MipCount, evaluated.Metrics.NormalMips.Count);
            Assert.AreEqual(TextureUsage.NormalMap, evaluated.Metrics.Usage);
        }

        private TextureAnalysisSettings CreateSettings(QualityProfile profile)
        {
            return new TextureAnalysisSettings { Cache = _store, Profile = profile };
        }

        private OptimizationResult Analyze(string guid)
        {
            return TextureAnalyzer.Analyze(guid, CreateSettings(QualityProfile.CreateStandard()), CancellationToken.None);
        }

        private static string CopyTexture(string name, string sourcePath)
        {
            string path = $"{WorkFolder}/{name}.png";
            Assert.IsTrue(AssetDatabase.CopyAsset(sourcePath, path), "テスト画像を複製できること: " + path);
            return AssetDatabase.AssetPathToGUID(path);
        }

        private static void AssertNoWork(OptimizationResult result)
        {
            Assert.AreEqual(0, result.Counters.ImportCount, "インポート 0 回");
            Assert.AreEqual(0, result.Counters.DecodedMipCount, "復号 0 回");
            Assert.AreEqual(0, result.Counters.MetricsEvaluationCount, "指標計算 0 回");
        }
    }
}
