using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Threading;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace AstcOptimizerDev.Tests
{
    /// <summary>
    /// 作業領域の使い回し（解析のジョブ）。素材ごとに作業領域を作る場合と、結果が完全に同じであること、
    /// 終わった後に何も残らないことを確かめる。実際の Android インポートを使う。
    /// </summary>
    public class WorkspaceReuseTests
    {
        private const string ParentFolder = "Assets/AstcOptimizerDev";
        private const string WorkFolderName = "WorkspaceReuseTemp";
        private const string WorkFolder = ParentFolder + "/" + WorkFolderName;
        private const int MaxTicks = 10000;

        /// <summary>寸法・用途・mip の有無が違う素材（順に、色 512、色 300x200、法線、データ用、アルファ付き、単色 64）。</summary>
        private static readonly string[] SourceNames =
        {
            "Color_Main_512", "Color_NPOT_300x200", "Normal_256", "Mask_Linear_256", "Alpha_256", "Solid_64",
        };

        private string _tempRoot;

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

            _tempRoot = Path.Combine(Path.GetTempPath(), "AstcWorkspaceReuseTests_" + System.Guid.NewGuid().ToString("N"));
        }

        [TearDown]
        public void TearDown()
        {
            // 読み取り専用にしたテスト用のファイルを消せるように、属性を戻す。
            if (Directory.Exists(WorkFolder))
            {
                foreach (string file in Directory.GetFiles(WorkFolder))
                {
                    File.SetAttributes(file, FileAttributes.Normal);
                }
            }

            AssetDatabase.DeleteAsset(WorkFolder);
            TemporaryTextureWorkspace.CleanupStaleSessions();
            if (Directory.Exists(_tempRoot))
            {
                Directory.Delete(_tempRoot, true);
            }
        }

        [Test]
        public void SharedWorkspace_ResultsEqualStandalone_InBothOrders()
        {
            List<string> guids = SourceNames.Select(SourceGuid).ToList();
            Dictionary<string, List<string>> expected = guids.ToDictionary(guid => guid, guid => Describe(Analyze(guid, null)));

            foreach (bool isReversed in new[] { false, true })
            {
                using (ReusableTextureWorkspace workspace = new ReusableTextureWorkspace())
                {
                    foreach (string guid in isReversed ? Enumerable.Reverse(guids) : guids)
                    {
                        CollectionAssert.AreEqual(expected[guid], Describe(Analyze(guid, workspace)), $"{AssetDatabase.GUIDToAssetPath(guid)} (reversed={isReversed})");
                    }
                }

                Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot), "作業領域が残らないこと。");
            }
        }

        [Test]
        public void SharedWorkspace_SameSettingsDifferentContent_IsReimported()
        {
            // 設定がまったく同じ 2 つの素材を続けて解析しても、2 つ目が 1 つ目の結果にならないこと。
            string first = CopyTexture("Color_Main_512", "SameSettingsA");
            string second = CopyTexture("Color_NoMip_256", "SameSettingsB");
            CopyImporterSettings(first, second);
            List<string> expectedFirst = Describe(Analyze(first, null));
            List<string> expectedSecond = Describe(Analyze(second, null));
            CollectionAssert.AreNotEqual(expectedFirst, expectedSecond, "テストの前提: 2 つの素材の結果は違う。");

            using (ReusableTextureWorkspace workspace = new ReusableTextureWorkspace())
            {
                CollectionAssert.AreEqual(expectedFirst, Describe(Analyze(first, workspace)));
                CollectionAssert.AreEqual(expectedSecond, Describe(Analyze(second, workspace)));
                CollectionAssert.AreEqual(expectedFirst, Describe(Analyze(first, workspace)));
            }
        }

        [Test]
        public void SharedWorkspace_DifferentExtensions_UseSeparateCopies()
        {
            string png = SourceGuid("Color_Main_512");
            string jpg = CreateJpg("Color_NoMip_256", "Photo");
            List<string> expectedPng = Describe(Analyze(png, null));
            List<string> expectedJpg = Describe(Analyze(jpg, null));

            using (ReusableTextureWorkspace workspace = new ReusableTextureWorkspace())
            {
                CollectionAssert.AreEqual(expectedPng, Describe(Analyze(png, workspace)));
                CollectionAssert.AreEqual(expectedJpg, Describe(Analyze(jpg, workspace)));
                CollectionAssert.AreEqual(expectedPng, Describe(Analyze(png, workspace)));

                string[] copies = Directory.GetFiles(workspace.GetOrCreate().SessionFolder)
                    .Select(Path.GetFileName)
                    .Where(name => !name.EndsWith(".meta") && name != TemporaryTextureWorkspace.OwnerMarkerFileName)
                    .ToArray();
                Assert.AreEqual(2, copies.Length, "作業コピーは拡張子ごとに 1 つ: " + string.Join(", ", copies));
            }
        }

        [Test]
        public void AcquireReusableCopy_ReplacesContent_OfTheSameCopy()
        {
            string first = SourceGuid("Color_Main_512");
            string second = SourceGuid("Solid_64");
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                string firstCopy = workspace.AcquireReusableCopy(first, out bool isFirstReplaced);
                Assert.IsFalse(isFirstReplaced);
                Assert.IsTrue(workspace.Owns(firstCopy));
                FileAssert.AreEqual(AssetDatabase.GUIDToAssetPath(first), firstCopy);

                string secondCopy = workspace.AcquireReusableCopy(second, out bool isSecondReplaced);
                Assert.IsTrue(isSecondReplaced);
                Assert.AreEqual(firstCopy, secondCopy, "同じ拡張子なら同じ作業コピーを使う。");
                FileAssert.AreEqual(AssetDatabase.GUIDToAssetPath(second), secondCopy);
            }
        }

        [Test]
        public void SharedWorkspace_ReadOnlySource_CanBeOverwrittenNextTime()
        {
            string readOnly = CopyTexture("Color_NoMip_256", "ReadOnly");
            string next = SourceGuid("Solid_64");
            File.SetAttributes(AssetDatabase.GUIDToAssetPath(readOnly), FileAttributes.ReadOnly);
            List<string> expectedNext = Describe(Analyze(next, null));

            using (ReusableTextureWorkspace workspace = new ReusableTextureWorkspace())
            {
                Analyze(readOnly, workspace);
                CollectionAssert.AreEqual(expectedNext, Describe(Analyze(next, workspace)));
            }
        }

        [Test]
        public void SharedWorkspace_AfterNotApplicable_NextTextureIsCorrect()
        {
            // 今の設定が ASTC ではない素材は、今の設定のインポートの直後に対象外で終わる。その次の素材が正しく解析できること。
            string nonAstc = CopyTexture("Color_NoMip_256", "NonAstc");
            TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GUIDToAssetPath(nonAstc));
            importer.SetPlatformTextureSettings(new TextureImporterPlatformSettings
            {
                name = AndroidImportSnapshot.AndroidPlatformName,
                overridden = true,
                format = TextureImporterFormat.ETC2_RGBA8,
            });
            importer.SaveAndReimport();
            string next = SourceGuid("Color_Main_512");
            List<string> expectedNext = Describe(Analyze(next, null));

            using (ReusableTextureWorkspace workspace = new ReusableTextureWorkspace())
            {
                Assert.AreEqual(OptimizationStatus.NotApplicable, Analyze(nonAstc, workspace).Status);
                CollectionAssert.AreEqual(expectedNext, Describe(Analyze(next, workspace)));
            }
        }

        [Test]
        public void Release_DeletesFolder_AndWorkspaceCanBeCreatedAgain()
        {
            ReusableTextureWorkspace workspace = new ReusableTextureWorkspace();
            Assert.IsFalse(workspace.IsCreated);
            workspace.Release();

            string firstFolder = workspace.GetOrCreate().SessionFolder;
            Assert.AreSame(workspace.GetOrCreate(), workspace.GetOrCreate());
            workspace.Release();
            Assert.IsFalse(workspace.IsCreated);
            Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot));

            string secondFolder = workspace.GetOrCreate().SessionFolder;
            Assert.AreNotEqual(firstFolder, secondFolder);
            workspace.Dispose();
            Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot));
        }

        [Test]
        public void Job_UsesOneWorkspace_LeavesNothing_AndDoesNotTouchSources()
        {
            List<string> guids = new List<string>
            {
                CopyTexture("Color_Main_512", "JobA"),
                CopyTexture("Normal_256", "JobB"),
                CopyTexture("Color_NoMip_256", "JobC"),
            };
            Dictionary<string, byte[]> before = ReadSourceFiles(guids);
            LocalCacheStore cache = new LocalCacheStore(Path.Combine(_tempRoot, "Cache"));
            AnalysisJob job = new AnalysisJob(guids, new SearchSettings { CompareAll = true }, new QualityProfile(), cache, null);

            HashSet<string> sessionFolders = new HashSet<string>();
            int ticks = 0;
            while (job.IsActive)
            {
                Assert.Less(++ticks, MaxTicks, "終わらない");
                job.Tick(0);
                string root = TextureTargetScope.ToolTemporaryRoot;
                if (Directory.Exists(root))
                {
                    sessionFolders.UnionWith(Directory.GetDirectories(root));
                }
            }

            job.Dispose();
            Assert.AreEqual(AnalysisJobStatus.Completed, job.Status);
            Assert.AreEqual(3, job.AnalyzedCount);
            Assert.AreEqual(1, sessionFolders.Count, "ジョブの間、作業領域は 1 つだけ。");
            Assert.IsFalse(AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot), "作業領域が残らないこと。");
            foreach (KeyValuePair<string, byte[]> pair in ReadSourceFiles(guids))
            {
                CollectionAssert.AreEqual(before[pair.Key], pair.Value, "元のファイルと .meta は変わらないこと: " + pair.Key);
            }

            // 単独の解析と同じ結果であること。
            foreach (OptimizationResult result in job.Results)
            {
                CollectionAssert.AreEqual(Describe(Analyze(result.Guid, null)), Describe(result), result.AssetPath);
            }
        }

        private static OptimizationResult Analyze(string guid, ReusableTextureWorkspace workspace)
        {
            TextureAnalysisSettings settings = new TextureAnalysisSettings { Workspace = workspace };
            settings.Search.CompareAll = true;
            return TextureAnalyzer.Analyze(guid, settings, CancellationToken.None);
        }

        /// <summary>結果を、指標の全項目（キャッシュと同じ変換。double を丸めない）を含む行の並びにする。</summary>
        private static List<string> Describe(OptimizationResult result)
        {
            List<string> lines = new List<string>
            {
                $"{result.Status}/{result.Usage}/{result.Width}x{result.Height}/mip{result.MipCount}/{result.CurrentFormat}",
            };
            if (result.BaselineMetrics != null)
            {
                lines.Add("Current " + JsonUtility.ToJson(CacheConverter.ToCache(result.BaselineMetrics)));
            }

            foreach (CandidateRecord record in result.Candidates)
            {
                string metrics = record.Metrics != null ? JsonUtility.ToJson(CacheConverter.ToCache(record.Metrics)) : "none";
                lines.Add($"{record.Candidate.Name} {metrics}");
            }

            return lines;
        }

        private static string SourceGuid(string name)
        {
            string guid = AssetDatabase.AssetPathToGUID($"{TestTextureGenerator.OutputFolder}/{name}.png");
            Assert.IsNotEmpty(guid, "テスト画像があること: " + name);
            return guid;
        }

        private static string CopyTexture(string sourceName, string name)
        {
            string path = $"{WorkFolder}/{name}.png";
            Assert.IsTrue(AssetDatabase.CopyAsset($"{TestTextureGenerator.OutputFolder}/{sourceName}.png", path), "テスト画像を複製できること: " + path);
            return AssetDatabase.AssetPathToGUID(path);
        }

        private static void CopyImporterSettings(string sourceGuid, string targetGuid)
        {
            TextureImporter source = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GUIDToAssetPath(sourceGuid));
            TextureImporter target = (TextureImporter)AssetImporter.GetAtPath(AssetDatabase.GUIDToAssetPath(targetGuid));
            EditorUtility.CopySerialized(source, target);
            target.SaveAndReimport();
        }

        private static string CreateJpg(string sourceName, string name)
        {
            Texture2D texture = new Texture2D(2, 2);
            texture.LoadImage(File.ReadAllBytes($"{TestTextureGenerator.OutputFolder}/{sourceName}.png"));
            string path = $"{WorkFolder}/{name}.jpg";
            File.WriteAllBytes(path, texture.EncodeToJPG(90));
            Object.DestroyImmediate(texture);
            AssetDatabase.ImportAsset(path, ImportAssetOptions.ForceSynchronousImport);
            return AssetDatabase.AssetPathToGUID(path);
        }

        private static Dictionary<string, byte[]> ReadSourceFiles(IEnumerable<string> guids)
        {
            Dictionary<string, byte[]> files = new Dictionary<string, byte[]>();
            foreach (string guid in guids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                files[path] = File.ReadAllBytes(path);
                files[path + ".meta"] = File.ReadAllBytes(path + ".meta");
            }

            return files;
        }
    }
}
