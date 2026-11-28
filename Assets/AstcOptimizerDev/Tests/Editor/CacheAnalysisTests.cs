using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace AstcOptimizerDev.Tests
{
    /// <summary>
    /// 永続キャッシュによる差分解析と再判定の統合テスト（仕様第10.6節）。実際の Android インポートを使う。
    /// Active build target が Android でない環境では Ignore する。
    /// </summary>
    public class CacheAnalysisTests
    {
        private const string SourcePath = TestTextureGenerator.OutputFolder + "/Color_NoMip_256.png";
        private const string ParentFolder = "Assets/AstcOptimizerDev";
        private const string WorkFolderName = "CacheTestTemp";
        private const string WorkFolder = ParentFolder + "/" + WorkFolderName;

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

            _cacheRoot = Path.Combine(Path.GetTempPath(), "AstcCacheAnalysisTests_" + System.Guid.NewGuid().ToString("N"));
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
        public void SecondAnalyze_DoesNoImportDecodeOrMetrics_AndKeepsResult()
        {
            string guid = CopyTexture("Same");

            OptimizationResult first = Analyze(guid);
            AssertAnalyzed(first);
            Assert.AreEqual(CacheLoadStatus.Missing, first.Counters.CacheLoadStatus);
            Assert.IsFalse(first.Counters.IsCurrentFromCache);
            Assert.Greater(first.Counters.ImportCount, 0);
            Assert.Greater(first.Counters.CandidateImportCount, 0, "1 回目は候補を評価すること。");

            OptimizationResult second = Analyze(guid);
            Assert.AreEqual(CacheLoadStatus.Loaded, second.Counters.CacheLoadStatus);
            Assert.IsTrue(second.Counters.IsCurrentFromCache);
            AssertNoWork(second);
            Assert.AreEqual(first.Counters.CandidateImportCount, second.Counters.CandidateCacheHitCount, "1 回目に評価した候補はすべて保存済みから返すこと。");
            AssertSameJudgement(first, second);
            Assert.AreEqual(first.CurrentBytes, second.CurrentBytes);
            Assert.AreEqual(first.CurrentFormat, second.CurrentFormat);
        }

        [Test]
        public void ChangingOneImage_ReevaluatesOnlyThatImage()
        {
            string changed = CopyTexture("Changed");
            string unchanged = CopyTexture("Unchanged");
            AssertAnalyzed(Analyze(changed));
            AssertAnalyzed(Analyze(unchanged));

            ModifyImage(AssetDatabase.GUIDToAssetPath(changed));

            OptimizationResult changedResult = Analyze(changed);
            AssertAnalyzed(changedResult);
            Assert.IsFalse(changedResult.Counters.IsCurrentFromCache, "元画像が変わった素材は現行から取り直す。");
            Assert.Greater(changedResult.Counters.ImportCount, 0);
            Assert.Greater(changedResult.Counters.CandidateImportCount, 0, "元画像が変わった素材は候補も評価し直す。");

            OptimizationResult unchangedResult = Analyze(unchanged);
            AssertNoWork(unchangedResult);
        }

        [Test]
        public void RejudgeWithChangedThresholds_DoesNoImport()
        {
            // Compare で全候補を評価・保存しておく。
            string guid = CopyTexture("Rejudge");
            TextureAnalysisSettings compare = CreateSettings();
            compare.Search.CompareAll = true;
            OptimizationResult analyzed = TextureAnalyzer.Analyze(guid, compare, CancellationToken.None);
            Assert.AreEqual(OptimizationStatus.Compared, analyzed.Status, analyzed.Reason);
            Assert.Greater(analyzed.Counters.CandidateImportCount, 0);

            // 同じ条件なら Analyze と同じ判定になる。
            OptimizationResult same = TextureAnalyzer.Rejudge(guid, compare, CancellationToken.None);
            AssertNoWork(same);
            AssertSameJudgement(analyzed, same);

            // 閾値を大きく緩めると、最小容量のグループが合格する。
            OptimizationResult relaxed = TextureAnalyzer.Rejudge(guid, CreateSettings(CreateLooseProfile()), CancellationToken.None);
            AssertNoWork(relaxed);
            Assert.AreEqual(OptimizationStatus.Recommend, relaxed.Status, relaxed.Reason);
            Assert.AreEqual(AstcBlockFormat.Astc12x12, relaxed.Recommended.Value.Format);

            // 既定の Strict では現行が絶対閾値を満たさないため現行維持（テスト画像の性質）。
            OptimizationResult strict = TextureAnalyzer.Rejudge(guid, CreateSettings(), CancellationToken.None);
            AssertNoWork(strict);
            Assert.AreEqual(OptimizationStatus.KeepCurrent, strict.Status, strict.Reason);
        }

        [Test]
        public void RejudgeNeedingUnsavedCandidates_IsNotAnalyzed_AndNothingPasses()
        {
            // 緩い閾値で解析すると、最小容量の 12x12 グループだけが評価・保存される（以降は早期終了）。
            string guid = CopyTexture("Tightened");
            OptimizationResult analyzed = TextureAnalyzer.Analyze(guid, CreateSettings(CreateLooseProfile()), CancellationToken.None);
            Assert.AreEqual(OptimizationStatus.Recommend, analyzed.Status, analyzed.Reason);

            // 現行比の悪化を一切許さないと 12x12 は不合格になり、保存されていない 10x10 以降が必要になる。
            QualityProfile tightened = CreateLooseProfile();
            tightened.ColorSsimDropMax = 0;
            tightened.ColorP99IncreaseMax = 0;
            OptimizationResult result = TextureAnalyzer.Rejudge(guid, CreateSettings(tightened), CancellationToken.None);

            AssertNoWork(result);
            Assert.AreEqual(OptimizationStatus.NotAnalyzed, result.Status, result.Reason);
            Assert.IsNull(result.Recommended);
            Assert.IsFalse(result.Candidates.Any(record => record.Outcome == CandidateOutcome.Passed));
        }

        [Test]
        public void RejudgeWithoutAnalysis_IsNotAnalyzed()
        {
            string guid = CopyTexture("NotAnalyzed");

            OptimizationResult result = TextureAnalyzer.Rejudge(guid, CreateSettings(), CancellationToken.None);

            Assert.AreEqual(OptimizationStatus.NotAnalyzed, result.Status, result.Reason);
            AssertNoWork(result);
        }

        [Test]
        public void MoveAndRename_KeepsCache()
        {
            string guid = CopyTexture("BeforeMove");
            AssertAnalyzed(Analyze(guid));

            string error = AssetDatabase.MoveAsset(AssetDatabase.GUIDToAssetPath(guid), WorkFolder + "/AfterMove.png");
            Assert.AreEqual(string.Empty, error);

            OptimizationResult moved = Analyze(guid);
            Assert.AreEqual(WorkFolder + "/AfterMove.png", moved.AssetPath);
            AssertNoWork(moved);
        }

        [Test]
        public void CorruptedCache_ReanalyzesOnlyThatTexture()
        {
            string broken = CopyTexture("Broken");
            string intact = CopyTexture("Intact");
            AssertAnalyzed(Analyze(broken));
            AssertAnalyzed(Analyze(intact));

            File.WriteAllText(_store.GetFilePath(broken), "{ broken");
            LogAssert.Expect(LogType.Warning, new Regex("未解析として扱います"));

            OptimizationResult reanalyzed = Analyze(broken);
            AssertAnalyzed(reanalyzed);
            Assert.AreEqual(CacheLoadStatus.Corrupted, reanalyzed.Counters.CacheLoadStatus);
            Assert.Greater(reanalyzed.Counters.ImportCount, 0);

            AssertNoWork(Analyze(broken));
            AssertNoWork(Analyze(intact));
        }

        /// <summary>
        /// テスト用の緩い閾値。テスト画像は既定の Strict では現行が絶対閾値を満たさず候補を評価しないため、
        /// 候補の評価・保存を確かめるテストではこれを使う。
        /// </summary>
        private static QualityProfile CreateLooseProfile()
        {
            QualityProfile profile = new QualityProfile();
            profile.ColorSsimMin = 0;
            profile.ColorMeanDeltaEMax = 1000;
            profile.ColorP99DeltaEMax = 1000;
            profile.ColorTileSsimMin = 0;
            profile.ColorSsimDropMax = 1;
            profile.ColorP99IncreaseMax = 1000;
            profile.SmallMipMeanDeltaEIncreaseMax = 1000;
            return profile;
        }

        [Test]
        public void StepRun_MatchesAnalyze_AndYieldsPerStage()
        {
            string syncGuid = CopyTexture("Sync");
            string stepGuid = CopyTexture("Stepped");
            TextureAnalysisSettings settings = CreateCompareSettings();
            OptimizationResult expected = TextureAnalyzer.Analyze(syncGuid, settings, CancellationToken.None);

            int steps = 0;
            OptimizationResult actual;
            using (TextureAnalysisRun run = TextureAnalyzer.CreateAnalysisRun(stepGuid, CreateCompareSettings(), CancellationToken.None))
            {
                while (!run.Step())
                {
                    steps++;
                    Assert.IsNotNull(run.Stage);
                }

                actual = run.Result;
            }

            // 現行・参照・候補ごとに制御を返すので、候補数より多くのステップに分かれる。
            Assert.Greater(steps, actual.Counters.CandidateImportCount);
            AssertSameJudgement(expected, actual);
        }

        [Test]
        public void DisposeMidRun_RemovesWorkspace_AndKeepsEvaluatedCandidates()
        {
            string guid = CopyTexture("Interrupted");
            int evaluatedBeforeStop;
            using (TextureAnalysisRun run = TextureAnalyzer.CreateAnalysisRun(guid, CreateCompareSettings(), CancellationToken.None))
            {
                while (run.Result.Counters.CandidateImportCount < 2)
                {
                    Assert.IsFalse(run.Step(), "候補を 2 つ評価する前に終わらないこと。");
                }

                evaluatedBeforeStop = run.Result.Counters.CandidateImportCount;
                run.Dispose();
                Assert.AreEqual(OptimizationStatus.Cancelled, run.Result.Status);
                Assert.IsTrue(run.IsFinished);
            }

            Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot), "中断しても作業領域が残らないこと。");

            OptimizationResult resumed = TextureAnalyzer.Analyze(guid, CreateCompareSettings(), CancellationToken.None);
            Assert.AreEqual(OptimizationStatus.Compared, resumed.Status, resumed.Reason);
            Assert.AreEqual(evaluatedBeforeStop, resumed.Counters.CandidateCacheHitCount, "中断前に評価した候補は保存済みから返す。");
            Assert.AreEqual(resumed.Candidates.Count - evaluatedBeforeStop, resumed.Counters.CandidateImportCount, "残りの候補だけを評価する。");
        }

        [Test]
        public void SourceChangedDuringRun_IsNotAnalyzed_AndNothingIsSaved()
        {
            string guid = CopyTexture("ChangedDuringRun");
            OptimizationResult result;
            using (TextureAnalysisRun run = TextureAnalyzer.CreateAnalysisRun(guid, CreateSettings(CreateLooseProfile()), CancellationToken.None))
            {
                // 最初のステップで入力指紋を計算し、次のステップで作業コピーを作る。その間に元画像を書き換える。
                Assert.IsFalse(run.Step());
                ModifyImage(AssetDatabase.GUIDToAssetPath(guid));
                result = run.RunToEnd();
            }

            Assert.AreEqual(OptimizationStatus.NotAnalyzed, result.Status, result.Reason);
            StringAssert.Contains("解析中に元画像が変わった", result.Reason);
            Assert.IsFalse(File.Exists(_store.GetFilePath(guid)), "古い指紋で何も保存しないこと。");
            Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot), "作業領域が残らないこと。");

            // 改めて解析すれば新しい内容で評価できる。
            AssertAnalyzed(Analyze(guid));
        }

        private TextureAnalysisSettings CreateCompareSettings()
        {
            TextureAnalysisSettings settings = CreateSettings();
            settings.Search.CompareAll = true;
            return settings;
        }

        private TextureAnalysisSettings CreateSettings(QualityProfile profile = null)
        {
            return new TextureAnalysisSettings { Cache = _store, Profile = profile ?? new QualityProfile() };
        }

        /// <summary>緩い閾値で解析する（候補を評価・保存させるため）。</summary>
        private OptimizationResult Analyze(string guid)
        {
            return TextureAnalyzer.Analyze(guid, CreateSettings(CreateLooseProfile()), CancellationToken.None);
        }

        [Test]
        public void ExtraCandidate_IsEvaluated_WithoutChangingJudgement_AndCachedForNextTime()
        {
            string guid = CopyTexture("Extra");
            OptimizationResult first = Analyze(guid);
            CandidateRecord pending = first.Candidates.FirstOrDefault(record => record.Outcome == CandidateOutcome.NotEvaluated);
            Assert.IsNotNull(pending, "探索で評価しなかった形式があること: " + first.Reason);
            CompressionCandidate extra = pending.Candidate;

            TextureAnalysisSettings settings = CreateSettings(CreateLooseProfile());
            settings.ExtraCandidates = new[] { extra };
            OptimizationResult evaluated = TextureAnalyzer.Analyze(guid, settings, CancellationToken.None);

            CandidateRecord record = evaluated.Candidates.Single(r => r.Candidate.Equals(extra));
            Assert.AreNotEqual(CandidateOutcome.NotEvaluated, record.Outcome, "追加の形式は評価済みになる");
            Assert.IsNotNull(record.Metrics);
            Assert.AreEqual(1, evaluated.Counters.CandidateImportCount, "インポートするのは追加の形式だけ");
            Assert.AreEqual(first.Status, evaluated.Status, "判定は変えない");
            Assert.AreEqual(first.Recommended, evaluated.Recommended, "推奨は変えない");
            Assert.AreSame(settings.Profile, evaluated.Profile, "結果に判定に使った基準を記録する");

            OptimizationResult again = TextureAnalyzer.Analyze(guid, settings, CancellationToken.None);
            Assert.AreEqual(0, again.Counters.ImportCount, "2 回目は保存済みの測定値を使う（インポートしない）");
            Assert.AreEqual(record.Outcome, again.Candidates.Single(r => r.Candidate.Equals(extra)).Outcome);

            // 追加の形式を指定しない通常の解析・再判定でも、保存済みの測定値があれば評価済みとして出す（「未評価」に戻らない）。
            OptimizationResult plain = Analyze(guid);
            Assert.AreEqual(0, plain.Counters.ImportCount);
            Assert.AreEqual(record.Outcome, plain.Candidates.Single(r => r.Candidate.Equals(extra)).Outcome, "通常の解析");
            Assert.AreEqual(first.Status, plain.Status, "判定は変えない");
            Assert.AreEqual(first.Recommended, plain.Recommended);

            OptimizationResult rejudged = TextureAnalyzer.Rejudge(guid, CreateSettings(CreateLooseProfile()), CancellationToken.None);
            Assert.AreEqual(record.Outcome, rejudged.Candidates.Single(r => r.Candidate.Equals(extra)).Outcome, "再判定");
            Assert.AreEqual(first.Recommended, rejudged.Recommended);
        }

        [Test]
        public void NonAstcCurrent_IsCached_AndJudgedWithoutImport()
        {
            // NPOT + mipmap の画像は、Android の実効形式が ASTC にならない（RGBA32）ため評価対象外。
            string guid = CopyTexture("NonAstc", TestTextureGenerator.OutputFolder + "/Color_NPOT_300x200.png");

            OptimizationResult first = Analyze(guid);
            Assert.AreEqual(OptimizationStatus.NotApplicable, first.Status, first.Reason);
            Assert.Greater(first.Counters.ImportCount, 0, "1 回目は今の設定をインポートして確かめる");

            OptimizationResult second = Analyze(guid);
            Assert.AreEqual(OptimizationStatus.NotApplicable, second.Status, second.Reason);
            Assert.AreEqual(0, second.Counters.ImportCount, "2 回目は保存済みの結果で対象外と判定する（インポートしない）");
            Assert.AreEqual(first.Reason, second.Reason);

            OptimizationResult rejudged = TextureAnalyzer.Rejudge(guid, CreateSettings(CreateLooseProfile()), CancellationToken.None);
            Assert.AreEqual(OptimizationStatus.NotApplicable, rejudged.Status, "再判定でも「未解析」ではなく対象外");
        }

        private static string CopyTexture(string name, string sourcePath = SourcePath)
        {
            string path = $"{WorkFolder}/{name}.png";
            Assert.IsTrue(AssetDatabase.CopyAsset(sourcePath, path), "テスト画像を複製できること: " + path);
            return AssetDatabase.AssetPathToGUID(path);
        }

        /// <summary>元画像の 1 画素だけを変える（内容のハッシュが変わる）。</summary>
        private static void ModifyImage(string assetPath)
        {
            Texture2D texture = new Texture2D(2, 2, TextureFormat.RGBA32, false);
            try
            {
                Assert.IsTrue(texture.LoadImage(File.ReadAllBytes(assetPath)));
                Color32 pixel = texture.GetPixel(0, 0);
                texture.SetPixel(0, 0, new Color32((byte)(255 - pixel.r), (byte)(255 - pixel.g), (byte)(255 - pixel.b), pixel.a));
                File.WriteAllBytes(assetPath, texture.EncodeToPNG());
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(texture);
            }

            AssetDatabase.ImportAsset(assetPath, ImportAssetOptions.ForceSynchronousImport);
        }

        private static void AssertAnalyzed(OptimizationResult result)
        {
            bool isJudged = result.Status == OptimizationStatus.Recommend || result.Status == OptimizationStatus.KeepCurrent;
            Assert.IsTrue(isJudged || result.Status == OptimizationStatus.ReviewRequired, $"解析できること: {result.Status} {result.Reason}");
        }

        private static void AssertNoWork(OptimizationResult result)
        {
            Assert.AreEqual(0, result.Counters.ImportCount, "インポート 0 回");
            Assert.AreEqual(0, result.Counters.DecodedMipCount, "復号 0 回");
            Assert.AreEqual(0, result.Counters.MetricsEvaluationCount, "指標計算 0 回");
        }

        private static void AssertSameJudgement(OptimizationResult expected, OptimizationResult actual)
        {
            Assert.AreEqual(expected.Status, actual.Status, actual.Reason);
            Assert.AreEqual(expected.Recommended, actual.Recommended);
            Assert.AreEqual(expected.ReferenceRecommendation, actual.ReferenceRecommendation);
            CollectionAssert.AreEqual(
                expected.Candidates.Select(record => record.Candidate.Name + ":" + record.Outcome).ToList(),
                actual.Candidates.Select(record => record.Candidate.Name + ":" + record.Outcome).ToList());
        }
    }
}
