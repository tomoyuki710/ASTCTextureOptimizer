using System.Collections.Generic;
using System.IO;
using System.Text.RegularExpressions;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;
using UnityEngine.TestTools;

namespace AstcOptimizerDev.Tests
{
    /// <summary>解析ジョブ（ステップ実行・件数・キャンセル・中断・再開）の統合テスト。実際の Android インポートを使う。</summary>
    public class AnalysisJobTests
    {
        private const string SourcePath = TestTextureGenerator.OutputFolder + "/Color_NoMip_256.png";
        private const string ParentFolder = "Assets/AstcOptimizerDev";
        private const string WorkFolderName = "JobTestTemp";
        private const string WorkFolder = ParentFolder + "/" + WorkFolderName;
        private const string MissingGuid = "00000000000000000000000000000abc";
        private const int MaxTicks = 10000;

        private string _tempRoot;
        private LocalCacheStore _cache;
        private AnalysisJobStateStore _stateStore;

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

            _tempRoot = Path.Combine(Path.GetTempPath(), "AstcJobTests_" + System.Guid.NewGuid().ToString("N"));
            _cache = new LocalCacheStore(Path.Combine(_tempRoot, "Cache"));
            _stateStore = new AnalysisJobStateStore(Path.Combine(_tempRoot, "Jobs", "LastJob.json"));
        }

        [TearDown]
        public void TearDown()
        {
            AssetDatabase.DeleteAsset(WorkFolder);
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, true);
            }
        }

        [Test]
        public void EmptyTargets_CompletesImmediately()
        {
            AnalysisJob job = CreateJob(new List<string>());

            Assert.AreEqual(AnalysisJobStatus.Completed, job.Status);
            Assert.AreEqual(1f, job.Progress);
            Assert.IsTrue(_stateStore.TryLoad(out AnalysisJobState state));
            Assert.AreEqual(AnalysisJobStatus.Completed, state.status);
        }

        [Test]
        public void RunToEnd_CountsResults_AndProgressNeverGoesBack()
        {
            List<string> targets = new List<string> { CopyTexture("A"), MissingGuid, CopyTexture("B") };
            AnalysisJob job = CreateJob(targets);

            List<float> progress = RunToEnd(job);

            Assert.AreEqual(AnalysisJobStatus.Completed, job.Status, job.Reason);
            Assert.AreEqual(3, job.ProcessedCount);
            Assert.AreEqual(3, job.Results.Count);
            Assert.AreEqual(2, job.SucceededCount);
            Assert.AreEqual(1, job.SkippedCount, "存在しない GUID は対象外として数える。");
            Assert.AreEqual(2, job.AnalyzedCount);
            Assert.AreEqual(0, job.CachedCount);
            Assert.AreEqual(1f, job.Progress);
            for (int i = 1; i < progress.Count; i++)
            {
                Assert.GreaterOrEqual(progress[i], progress[i - 1], "進捗は後退しない。");
            }

            Assert.IsTrue(progress.Count > targets.Count, "1 回の Tick（予算 0）で 1 ステップずつ進むこと。");
        }

        [Test]
        public void SecondJob_IsAllCached()
        {
            List<string> targets = new List<string> { CopyTexture("C1"), CopyTexture("C2") };
            RunToEnd(CreateJob(targets));

            AnalysisJob second = CreateJob(targets);
            RunToEnd(second);

            Assert.AreEqual(AnalysisJobStatus.Completed, second.Status);
            Assert.AreEqual(2, second.CachedCount);
            Assert.AreEqual(0, second.AnalyzedCount);
            foreach (OptimizationResult result in second.Results)
            {
                Assert.AreEqual(0, result.Counters.ImportCount);
            }
        }

        [Test]
        public void Cancel_StopsAtBoundary_AndResumeReusesEvaluatedCandidates()
        {
            string guid = CopyTexture("Cancel");
            SearchSettings compare = new SearchSettings { CompareAll = true };
            AnalysisJob job = new AnalysisJob(new List<string> { guid }, compare, new QualityProfile(), _cache, _stateStore);

            int ticks = 0;
            while (job.LastProgress == null || job.LastProgress.Candidate == null || job.LastProgress.CandidateIndex < 2)
            {
                Assert.Less(++ticks, MaxTicks);
                job.Tick(0);
            }

            int evaluatedBeforeCancel = job.LastProgress.CandidateIndex;
            job.RequestCancel();
            Assert.AreEqual(AnalysisJobStatus.Cancelling, job.Status);
            job.Tick(0);

            Assert.AreEqual(AnalysisJobStatus.Cancelled, job.Status);
            Assert.AreEqual(0, job.ProcessedCount, "途中で止めた 1 件は処理済みに数えない。");
            Assert.AreEqual(1, job.InterruptedCount);
            Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot), "作業領域が残らないこと。");

            Assert.IsTrue(_stateStore.TryLoad(out AnalysisJobState state));
            Assert.AreEqual(AnalysisJobStatus.Cancelled, state.status);
            Assert.IsTrue(state.CanResume);
            Assert.IsTrue(state.search.CompareAll, "設定も保存されること。");

            AnalysisJob resumed = AnalysisJob.CreateResumed(state, _cache, _stateStore);
            RunToEnd(resumed);
            Assert.AreEqual(AnalysisJobStatus.Completed, resumed.Status);
            OptimizationResult result = resumed.Results[0];
            Assert.AreEqual(OptimizationStatus.Compared, result.Status, result.Reason);
            Assert.GreaterOrEqual(result.Counters.CandidateCacheHitCount, evaluatedBeforeCancel, "キャンセル前に評価した候補は保存済みから返す。");
            Assert.AreEqual(result.Candidates.Count - result.Counters.CandidateCacheHitCount, result.Counters.CandidateImportCount);
        }

        [Test]
        public void Interrupt_SavesInterruptedState()
        {
            AnalysisJob job = CreateJob(new List<string> { CopyTexture("Interrupt") });
            job.Tick(0);
            job.Interrupt("テストによる中断");

            Assert.AreEqual(AnalysisJobStatus.Interrupted, job.Status);
            Assert.IsTrue(_stateStore.TryLoad(out AnalysisJobState state));
            Assert.AreEqual(AnalysisJobStatus.Interrupted, state.status);
            StringAssert.Contains("テストによる中断", state.reason);
            Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot));
        }

        [Test]
        public void CorruptedStateFile_IsTreatedAsNoJob()
        {
            Directory.CreateDirectory(Path.GetDirectoryName(_stateStore.Path));
            File.WriteAllText(_stateStore.Path, "{ broken");
            LogAssert.Expect(LogType.Warning, new Regex("ジョブなしとして扱います"));

            Assert.IsFalse(_stateStore.TryLoad(out AnalysisJobState state));
            Assert.IsNull(state);
        }

        [Test]
        public void Rejudge_AfterAnalyze_HasNoImports_AndSameJudgement()
        {
            List<string> targets = new List<string> { CopyTexture("R1"), CopyTexture("R2") };
            AnalysisJob analyzed = CreateJob(targets);
            RunToEnd(analyzed);

            AnalysisJob rejudged = CreateJob(targets, AnalysisJobMode.Rejudge);
            RunToEnd(rejudged);

            Assert.AreEqual(AnalysisJobStatus.Completed, rejudged.Status, rejudged.Reason);
            Assert.AreEqual(AnalysisJobMode.Rejudge, rejudged.Mode);
            Assert.AreEqual(2, rejudged.CachedCount);
            Assert.AreEqual(0, rejudged.AnalyzedCount);
            for (int i = 0; i < targets.Count; i++)
            {
                OptimizationResult result = rejudged.Results[i];
                Assert.AreEqual(0, result.Counters.ImportCount, "再判定はインポートしない");
                Assert.AreEqual(0, result.Counters.DecodedMipCount, "再判定は復号しない");
                Assert.AreEqual(analyzed.Results[i].Status, result.Status);
                Assert.AreEqual(analyzed.Results[i].Recommended, result.Recommended);
            }
        }

        [Test]
        public void Rejudge_WithoutMeasurements_CountsAsNotAnalyzed_NotInterrupted()
        {
            AnalysisJob job = CreateJob(new List<string> { CopyTexture("NoCache") }, AnalysisJobMode.Rejudge);
            RunToEnd(job);

            Assert.AreEqual(AnalysisJobStatus.Completed, job.Status, job.Reason);
            Assert.AreEqual(OptimizationStatus.NotAnalyzed, job.Results[0].Status);
            Assert.AreEqual(1, job.NotAnalyzedCount);
            Assert.AreEqual(0, job.InterruptedCount, "測定値が無いだけなので中断には数えない");
            Assert.AreEqual(0, job.Results[0].Counters.ImportCount);
        }

        [Test]
        public void Rejudge_ModeIsSaved_AndResumedAsRejudge()
        {
            AnalysisJob job = CreateJob(new List<string> { CopyTexture("M1"), CopyTexture("M2") }, AnalysisJobMode.Rejudge);
            job.Interrupt("テスト");
            job.Dispose();

            Assert.IsTrue(_stateStore.TryLoad(out AnalysisJobState state));
            Assert.AreEqual(AnalysisJobMode.Rejudge, state.mode);
            using (AnalysisJob resumed = AnalysisJob.CreateResumed(state, _cache, _stateStore))
            {
                Assert.AreEqual(AnalysisJobMode.Rejudge, resumed.Mode);
            }
        }

        [Test]
        public void OldStateFileWithoutMode_LoadsAsAnalyze()
        {
            AnalysisJob job = CreateJob(new List<string> { MissingGuid }, AnalysisJobMode.Rejudge);
            job.Dispose();
            string path = Path.Combine(_tempRoot, "Jobs", "LastJob.json");
            string json = File.ReadAllText(path);
            Assert.IsTrue(json.Contains("\"mode\":1"), json);
            File.WriteAllText(path, json.Replace("\"mode\":1,", string.Empty));

            Assert.IsTrue(_stateStore.TryLoad(out AnalysisJobState state));
            Assert.AreEqual(AnalysisJobMode.Analyze, state.mode, "mode の無い古い状態ファイルは解析として読む");
        }

        private AnalysisJob CreateJob(List<string> targets, AnalysisJobMode mode = AnalysisJobMode.Analyze)
        {
            return new AnalysisJob(targets, new SearchSettings(), CreateLooseProfile(), _cache, _stateStore, mode);
        }

        /// <summary>予算 0 で Tick を繰り返して最後まで進め、各 Tick 後の進捗率を返す。</summary>
        private static List<float> RunToEnd(AnalysisJob job)
        {
            List<float> progress = new List<float>();
            int ticks = 0;
            while (job.IsActive)
            {
                Assert.Less(++ticks, MaxTicks, "終わらない");
                job.Tick(0);
                progress.Add(job.Progress);
            }

            job.Dispose();
            return progress;
        }

        private static string CopyTexture(string name)
        {
            string path = $"{WorkFolder}/{name}.png";
            Assert.IsTrue(AssetDatabase.CopyAsset(SourcePath, path), "テスト画像を複製できること: " + path);
            return AssetDatabase.AssetPathToGUID(path);
        }

        /// <summary>テスト画像は既定の Strict では現行が不合格で候補を評価しないため、緩い閾値を使う。</summary>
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
    }
}
