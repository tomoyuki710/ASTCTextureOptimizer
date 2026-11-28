using System;
using System.Collections.Generic;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace AstcOptimizerDev.Tests
{
    /// <summary>法線マップとデータ用テクスチャ（Phase 5）の分類・復号・指標・判定・キャッシュの単体テスト。</summary>
    public class NormalAndLinearDataTests
    {
        private static readonly MetricsParameters Parameters = MetricsParameters.CreateDefault();
        private static readonly QualityProfile Profile = new QualityProfile();

        // --- 分類 ---

        [Test]
        public void ClassifyReference_NormalMapAndLinearData_IgnoreAlpha()
        {
            DecodedMip withAlpha = TestImages.Solid(8, 8, 255, 128, 128, 40);
            List<DecodedMip> mips = new List<DecodedMip> { withAlpha };
            Assert.AreEqual(TextureUsage.NormalMap, TextureUsageClassifier.ClassifyReference(TextureUsage.NormalMap, mips));
            Assert.AreEqual(TextureUsage.LinearData, TextureUsageClassifier.ClassifyReference(TextureUsage.LinearData, mips));
            Assert.AreEqual(TextureUsage.ColorWithAlpha, TextureUsageClassifier.ClassifyReference(TextureUsage.Color, mips), "色はこれまでどおりアルファの有無で分ける。");
        }

        [TestCase("Normal_256.png", TextureUsage.NormalMap)]
        [TestCase("Mask_Linear_256.png", TextureUsage.LinearData)]
        [TestCase("Color_Main_512.png", TextureUsage.Color)]
        public void ClassifyBySettings_ByTextureTypeAndSrgb(string fileName, TextureUsage expected)
        {
            TestTextureGenerator.GenerateAll();
            string guid = AssetDatabase.AssetPathToGUID(TestTextureGenerator.OutputFolder + "/" + fileName);
            UsageClassification classification = TextureUsageClassifier.ClassifyBySettings(AndroidImportSnapshot.Capture(guid));
            Assert.AreEqual(expected, classification.Usage, classification.Reason);
        }

        // --- 法線の復号 ---

        [Test]
        public void NormalDecoding_Dxt5nm_UsesAlphaAndGreen_AndReconstructsZ()
        {
            // x = A、y = G。R・B は使わない。
            DecodedNormals flat = NormalDecoding.Decode(TestImages.Solid(1, 1, 0, 128, 0, 128), NormalMapEncoding.DXT5nm);
            AssertVector(flat, 0, 0, 0, 1, 0.01);

            DecodedNormals tiltedX = NormalDecoding.Decode(TestImages.Solid(1, 1, 255, 128, 128, 255), NormalMapEncoding.DXT5nm);
            AssertVector(tiltedX, 0, 1, 0, 0, 0.01);

            DecodedNormals tiltedY = NormalDecoding.Decode(TestImages.Solid(1, 1, 255, 0, 0, 128), NormalMapEncoding.DXT5nm);
            AssertVector(tiltedY, 0, 0, -1, 0, 0.01);
        }

        [Test]
        public void NormalDecoding_Xyz_UsesRgbAndNormalizes()
        {
            DecodedNormals normals = NormalDecoding.Decode(TestImages.Solid(1, 1, 255, 128, 128, 0), NormalMapEncoding.XYZ);
            AssertVector(normals, 0, 1, 0, 0, 0.01);
            float length = Mathf.Sqrt((normals.Vectors[0] * normals.Vectors[0]) + (normals.Vectors[1] * normals.Vectors[1]) + (normals.Vectors[2] * normals.Vectors[2]));
            Assert.AreEqual(1f, length, 1e-5f);
        }

        [Test]
        public void NormalDecoding_CheckReferenceLayout_Dxt5nmNeedsRed255()
        {
            Assert.IsNull(NormalDecoding.CheckReferenceLayout(TestImages.Solid(4, 4, 255, 100, 100, 50), NormalMapEncoding.DXT5nm));
            Assert.IsNotNull(NormalDecoding.CheckReferenceLayout(TestImages.Solid(4, 4, 100, 100, 100, 50), NormalMapEncoding.DXT5nm));
            Assert.IsNull(NormalDecoding.CheckReferenceLayout(TestImages.Solid(4, 4, 100, 100, 100, 50), NormalMapEncoding.XYZ), "XYZ では並びの確認をしない。");
        }

        // --- 法線の指標 ---

        [Test]
        public void NormalMetrics_Identical_ZeroAngle()
        {
            DecodedNormals normals = NormalDecoding.Decode(TestImages.Textured(64, 64), NormalMapEncoding.DXT5nm);
            MipNormalMetrics metrics = NormalMetrics.Evaluate(normals, normals, 0, Parameters);
            Assert.AreEqual(0.0, metrics.MeanAngle);
            Assert.AreEqual(0.0, metrics.P99Angle);
            Assert.AreEqual(0.0, metrics.MaxAngle);
            Assert.AreEqual(0, metrics.InvalidPixelCount);
        }

        [Test]
        public void NormalMetrics_Perpendicular_NinetyDegrees()
        {
            DecodedNormals up = CreateNormals(32, 32, (x, y) => new Vector3(0, 0, 1));
            DecodedNormals side = CreateNormals(32, 32, (x, y) => new Vector3(1, 0, 0));
            MipNormalMetrics metrics = NormalMetrics.Evaluate(up, side, 0, Parameters);
            Assert.AreEqual(90.0, metrics.MeanAngle, 1e-4);
            Assert.AreEqual(90.0, metrics.P95Angle, 0.01);
            Assert.AreEqual(90.0, metrics.P99Angle, 0.01);
            Assert.AreEqual(90.0, metrics.MaxAngle, 1e-4);
        }

        [Test]
        public void NormalMetrics_LocalError_WorstTileAndPercentiles()
        {
            // 128x128 の隅の 16x16（全体の 1/64 = 1.5625%）だけ 10 度ずらす。
            Vector3 tilted = new Vector3(Mathf.Sin(10 * Mathf.Deg2Rad), 0, Mathf.Cos(10 * Mathf.Deg2Rad));
            DecodedNormals reference = CreateNormals(128, 128, (x, y) => new Vector3(0, 0, 1));
            DecodedNormals candidate = CreateNormals(128, 128, (x, y) => x >= 112 && y >= 112 ? tilted : new Vector3(0, 0, 1));
            MipNormalMetrics metrics = NormalMetrics.Evaluate(reference, candidate, 0, Parameters);

            Assert.AreEqual(10.0 / 64, metrics.MeanAngle, 1e-3);
            Assert.AreEqual(10.0, metrics.P99Angle, 0.01, "1.5625% の画素が 10 度なので p99 は 10 度。");
            Assert.AreEqual(0.0, metrics.P95Angle, 0.01, "p95 は誤差の無い画素。");
            Assert.AreEqual(64, metrics.TileSize);
            Assert.IsTrue(metrics.MaxTileMeanAngle.HasValue);
            Assert.AreEqual(10.0 / 16, metrics.MaxTileMeanAngle.Value, 1e-3, "64px のタイルの 1/16 が 10 度。");
            Assert.AreEqual(64, metrics.WorstTileX);
            Assert.AreEqual(64, metrics.WorstTileY);
        }

        [Test]
        public void NormalMetrics_InvalidPixels_AreCountedAndExcluded()
        {
            DecodedNormals reference = CreateNormals(8, 8, (x, y) => new Vector3(0, 0, 1));
            DecodedNormals candidate = CreateNormals(8, 8, (x, y) => x == 0 && y == 0 ? Vector3.zero : new Vector3(0, 0, 1));
            MipNormalMetrics metrics = NormalMetrics.Evaluate(reference, candidate, 0, Parameters);
            Assert.AreEqual(1, metrics.InvalidPixelCount);
            Assert.AreEqual(0.0, metrics.MaxAngle);
        }

        // --- データ用テクスチャの指標 ---

        [Test]
        public void ChannelMetrics_PerChannelErrors()
        {
            DecodedMip reference = TestImages.Solid(32, 32, 100, 100, 100, 100);
            DecodedMip candidate = TestImages.Solid(32, 32, 100, 110, 100, 95);
            MipChannelMetrics metrics = ChannelMetrics.Evaluate(reference, candidate, 0, Parameters);
            Assert.AreEqual(4, metrics.Channels.Count);
            Assert.AreEqual(0.0, metrics.Channels[0].Mae);
            Assert.AreEqual(10 / 255.0, metrics.Channels[1].Mae, 1e-12);
            Assert.AreEqual(10 / 255.0, metrics.Channels[1].P99, 1e-12);
            Assert.AreEqual(0.0, metrics.Channels[2].Mae);
            Assert.AreEqual(5 / 255.0, metrics.Channels[3].Max, 1e-12);
        }

        [Test]
        public void ChannelMetrics_BinaryChannel_MismatchRate()
        {
            // R は 0/255 の二値、G は中間値のノイズ（二値ではない）。候補は R の 1 行（64 画素 = 1/64）だけ反転させる。
            DecodedMip reference = TestImages.Create(64, 64, (x, y) => ((byte)((x / 8 + y / 8) % 2 == 0 ? 0 : 255), (byte)(64 + ((x * 7 + y * 13) % 128)), 128, 255));
            DecodedMip candidate = TestImages.Modify(reference, (x, y, rgba, offset) =>
            {
                if (y == 0)
                {
                    rgba[offset] = (byte)(255 - rgba[offset]);
                }

                return true;
            });
            MipChannelMetrics metrics = ChannelMetrics.Evaluate(reference, candidate, 0, Parameters);
            Assert.IsTrue(metrics.Channels[0].IsBinary);
            Assert.AreEqual(1.0 / 64, metrics.Channels[0].MismatchRate, 1e-12);
            Assert.IsFalse(metrics.Channels[1].IsBinary);
        }

        [Test]
        public void ChannelMetrics_WorstTile_IsChannelWithLargestTileError()
        {
            DecodedMip reference = TestImages.Solid(128, 128, 50, 50, 50, 50);
            DecodedMip candidate = TestImages.Modify(reference, (x, y, rgba, offset) =>
            {
                if (x < 32 && y >= 96)
                {
                    rgba[offset + 2] = 90;
                }

                return true;
            });
            MipChannelMetrics metrics = ChannelMetrics.Evaluate(reference, candidate, 0, Parameters);
            Assert.AreEqual(0, metrics.WorstTileX);
            Assert.AreEqual(64, metrics.WorstTileY);
            Assert.AreEqual(40 / 255.0 / 4, metrics.Channels[2].MaxTileMae.Value, 1e-7, "画素の誤差は float で持つので、その丸め分を許す。");
        }

        // --- 法線の判定 ---

        [Test]
        public void NormalPolicy_WithinThresholds_Passes()
        {
            NormalQualityPolicy policy = new NormalQualityPolicy();
            PolicyVerdict verdict = policy.Evaluate(Normal(NormalMip(0, 256, 1.5, 4.5, 9.0, 4.0)), Normal(NormalMip(0, 256, 1.0, 4.0, 8.0, 3.0)), Profile);
            Assert.AreEqual(PolicyOutcome.Pass, verdict.Outcome, string.Join("\n", verdict.Reasons));
        }

        [TestCase(2.1, 4.5, 9.0, 4.0, 0, TestName = "法線の平均の超過")]
        [TestCase(1.5, 5.1, 9.0, 4.0, 0, TestName = "法線の p95 の超過")]
        [TestCase(1.5, 4.5, 10.1, 4.0, 0, TestName = "法線の p99 の超過")]
        [TestCase(1.5, 4.5, 9.0, 5.1, 0, TestName = "法線のタイルの超過")]
        [TestCase(1.5, 4.5, 9.0, 4.0, 1, TestName = "法線の復号できない画素")]
        public void NormalPolicy_Violation_Fails(double mean, double p95, double p99, double tile, int invalid)
        {
            NormalQualityPolicy policy = new NormalQualityPolicy();
            MipNormalMetrics mip = NormalMip(0, 256, mean, p95, p99, tile);
            mip.InvalidPixelCount = invalid;
            PolicyVerdict verdict = policy.Evaluate(Normal(mip), Normal(NormalMip(0, 256, 1.0, 4.5, 8.0, 3.0)), Profile);
            Assert.AreEqual(PolicyOutcome.Fail, verdict.Outcome);
        }

        [Test]
        public void NormalPolicy_P95IncreaseOverBaseline_Fails()
        {
            NormalQualityPolicy policy = new NormalQualityPolicy();
            PolicyVerdict verdict = policy.Evaluate(Normal(NormalMip(0, 256, 1.0, 4.6, 8.0, 3.0)), Normal(NormalMip(0, 256, 0.5, 3.5, 6.0, 2.0)), Profile);
            Assert.AreEqual(PolicyOutcome.Fail, verdict.Outcome, "p95 の増加 1.1° > 1°");
        }

        [Test]
        public void NormalPolicy_JudgesTopMipOnly()
        {
            NormalQualityPolicy policy = new NormalQualityPolicy();
            CandidateMetrics baseline = Normal(NormalMip(0, 256, 1.0, 4.0, 8.0, 3.0), NormalMip(1, 128, 1.0, 4.0, 8.0, 3.0));
            CandidateMetrics candidate = Normal(NormalMip(0, 256, 1.0, 4.0, 8.0, 3.0), NormalMip(1, 128, 30.0, 60.0, 90.0, 40.0));
            Assert.AreEqual(PolicyOutcome.Pass, policy.Evaluate(candidate, baseline, Profile).Outcome, "mip 1 は判定しない。");
        }

        [Test]
        public void NormalPolicy_BaselineOverThreshold_FailsBaselineCheck()
        {
            NormalQualityPolicy policy = new NormalQualityPolicy();
            Assert.AreEqual(PolicyOutcome.Fail, policy.CheckBaseline(Normal(NormalMip(0, 256, 3.0, 6.0, 12.0, 6.0)), Profile).Outcome);
            Assert.AreEqual(PolicyOutcome.Pass, policy.CheckBaseline(Normal(NormalMip(0, 256, 1.0, 4.0, 8.0, 3.0)), Profile).Outcome);
        }

        // --- データ用テクスチャの判定 ---

        [Test]
        public void LinearDataPolicy_WithinThresholds_Passes()
        {
            LinearDataQualityPolicy policy = new LinearDataQualityPolicy();
            PolicyVerdict verdict = policy.Evaluate(Channels(ChannelMip(0, 256, 0.008, 0.04, 0.02)), Channels(ChannelMip(0, 256, 0.005, 0.035, 0.01)), Profile);
            Assert.AreEqual(PolicyOutcome.Pass, verdict.Outcome, string.Join("\n", verdict.Reasons));
        }

        [TestCase(0.011, 0.04, 0.02, TestName = "チャンネルの MAE の超過")]
        [TestCase(0.008, 0.051, 0.02, TestName = "チャンネルの p99 の超過")]
        [TestCase(0.008, 0.04, 0.031, TestName = "チャンネルのタイルの超過")]
        public void LinearDataPolicy_Violation_Fails(double mae, double p99, double tile)
        {
            LinearDataQualityPolicy policy = new LinearDataQualityPolicy();
            PolicyVerdict verdict = policy.Evaluate(Channels(ChannelMip(0, 256, mae, p99, tile)), Channels(ChannelMip(0, 256, 0.005, 0.045, 0.01)), Profile);
            Assert.AreEqual(PolicyOutcome.Fail, verdict.Outcome);
        }

        [Test]
        public void LinearDataPolicy_OneChannelOver_Fails()
        {
            LinearDataQualityPolicy policy = new LinearDataQualityPolicy();
            MipChannelMetrics candidate = ChannelMip(0, 256, 0.005, 0.04, 0.02);
            candidate.Channels[3].Mae = 0.02;
            Assert.AreEqual(PolicyOutcome.Fail, policy.Evaluate(Channels(candidate), Channels(ChannelMip(0, 256, 0.005, 0.04, 0.01)), Profile).Outcome, "A だけ超えても不合格。");
        }

        [Test]
        public void LinearDataPolicy_MismatchRate_OnlyForBinaryChannels()
        {
            LinearDataQualityPolicy policy = new LinearDataQualityPolicy();
            CandidateMetrics baseline = Channels(ChannelMip(0, 256, 0.005, 0.04, 0.01));

            MipChannelMetrics notBinary = ChannelMip(0, 256, 0.005, 0.04, 0.01);
            notBinary.Channels[0].MismatchRate = 0.1;
            Assert.AreEqual(PolicyOutcome.Pass, policy.Evaluate(Channels(notBinary), baseline, Profile).Outcome, "二値でないチャンネルは不一致率を見ない。");

            MipChannelMetrics binary = ChannelMip(0, 256, 0.005, 0.04, 0.01);
            binary.Channels[0].IsBinary = true;
            binary.Channels[0].MismatchRate = 0.006;
            Assert.AreEqual(PolicyOutcome.Fail, policy.Evaluate(Channels(binary), baseline, Profile).Outcome, "二値のチャンネルは不一致率 0.6% > 0.5% で不合格。");
        }

        [Test]
        public void LinearDataPolicy_P99IncreaseOverBaseline_Fails()
        {
            LinearDataQualityPolicy policy = new LinearDataQualityPolicy();
            PolicyVerdict verdict = policy.Evaluate(Channels(ChannelMip(0, 256, 0.005, 0.045, 0.01)), Channels(ChannelMip(0, 256, 0.003, 0.03, 0.01)), Profile);
            Assert.AreEqual(PolicyOutcome.Fail, verdict.Outcome, "p99 の増加 0.015 > 0.01");
        }

        // --- キャッシュ ---

        [Test]
        public void CacheConverter_RoundTrip_NormalAndChannelMetrics()
        {
            CandidateMetrics normal = Normal(NormalMip(0, 256, 1.25, 3.5, 7.75, 2.5));
            normal.Candidate = new CompressionCandidate(AstcBlockFormat.All[0], CompressorQuality.Best);
            normal.NormalMips[0].InvalidPixelCount = 3;
            normal.NormalMips[0].WorstTileX = 32;
            CandidateMetrics restoredNormal = RoundTrip(normal);
            Assert.AreEqual(TextureUsage.NormalMap, restoredNormal.Usage);
            Assert.AreEqual(1, restoredNormal.NormalMips.Count);
            Assert.AreEqual(7.75, restoredNormal.NormalMips[0].P99Angle);
            Assert.AreEqual(2.5, restoredNormal.NormalMips[0].MaxTileMeanAngle);
            Assert.AreEqual(3, restoredNormal.NormalMips[0].InvalidPixelCount);
            Assert.AreEqual(32, restoredNormal.NormalMips[0].WorstTileX);

            CandidateMetrics channels = Channels(ChannelMip(0, 256, 0.004, 0.03, 0.02));
            channels.Candidate = new CompressionCandidate(AstcBlockFormat.All[0], CompressorQuality.Best);
            channels.ChannelMips[0].Channels[2].IsBinary = true;
            channels.ChannelMips[0].Channels[2].MismatchRate = 0.002;
            channels.ChannelMips[0].Channels[3].MaxTileMae = null;
            CandidateMetrics restoredChannels = RoundTrip(channels);
            Assert.AreEqual(TextureUsage.LinearData, restoredChannels.Usage);
            Assert.AreEqual(4, restoredChannels.ChannelMips[0].Channels.Count);
            Assert.IsTrue(restoredChannels.ChannelMips[0].Channels[2].IsBinary);
            Assert.AreEqual(0.002, restoredChannels.ChannelMips[0].Channels[2].MismatchRate);
            Assert.IsNull(restoredChannels.ChannelMips[0].Channels[3].MaxTileMae);
            Assert.AreEqual(0.03, restoredChannels.ChannelMips[0].Channels[1].P99);
        }

        [Test]
        public void CacheConverter_OldEntryWithoutNewLists_StillLoads()
        {
            // Phase 5 より前に保存したファイル（normalMips・channelMips が無い）でも読めること。
            CacheCandidate entry = JsonUtility.FromJson<CacheCandidate>("{\"format\":\"" + AstcBlockFormat.All[0].Name + "\",\"quality\":100,\"payloadBytes\":10,\"usage\":\"Color\"}");
            Assert.IsTrue(CacheConverter.TryFromCache(entry, out CandidateMetrics metrics));
            Assert.AreEqual(0, metrics.NormalMips.Count);
            Assert.AreEqual(0, metrics.ChannelMips.Count);
        }

        // --- 比較ウィンドウ ---

        [Test]
        public void ComparisonLabels_WorstTile_ForNormalAndLinearData()
        {
            CandidateMetrics normal = Normal(NormalMip(0, 256, 1.0, 4.0, 8.0, 3.0));
            normal.NormalMips[0].WorstTileX = 96;
            normal.NormalMips[0].WorstTileY = 32;
            OptimizationResult normalResult = new OptimizationResult { Usage = TextureUsage.NormalMap, BaselineMetrics = normal };
            Assert.IsTrue(ComparisonLabels.TryGetWorstTile(new PreviewTarget(PreviewSource.Current), normalResult, 0, out RectInt normalTile));
            Assert.AreEqual(new RectInt(96, 32, 64, 64), normalTile);

            CandidateMetrics channels = Channels(ChannelMip(0, 256, 0.004, 0.03, 0.02));
            channels.ChannelMips[0].WorstTileX = 160;
            OptimizationResult channelResult = new OptimizationResult { Usage = TextureUsage.LinearData, BaselineMetrics = channels };
            Assert.IsTrue(ComparisonLabels.TryGetWorstTile(new PreviewTarget(PreviewSource.Current), channelResult, 0, out RectInt channelTile));
            Assert.AreEqual(new RectInt(160, 0, 64, 64), channelTile);
        }

        [Test]
        public void ComparisonLabels_UsageNames_AreJapanese()
        {
            Assert.AreEqual("法線マップ", ComparisonLabels.GetUsageName(TextureUsage.NormalMap));
            Assert.AreEqual("データ（Linear）", ComparisonLabels.GetUsageName(TextureUsage.LinearData));
            Assert.AreEqual("色", ComparisonLabels.GetUsageName(TextureUsage.Color));
        }

        [Test]
        public void PreviewTextureBuilder_NormalDisplayAndHeatmap()
        {
            DecodedMip a = TestImages.Solid(4, 4, 255, 128, 128, 128);
            DecodedMip b = TestImages.Solid(4, 4, 255, 128, 128, 255);
            Texture2D display = PreviewTextureBuilder.BuildDisplay(a, false, PreviewChannel.Normal, PreviewBackground.Black, PreviewFilter.Point, TextureUsage.NormalMap, NormalMapEncoding.DXT5nm);
            Texture2D heatmap = PreviewTextureBuilder.BuildHeatmap(a, b, PreviewFilter.Point, TextureUsage.NormalMap, NormalMapEncoding.DXT5nm);
            try
            {
                Color32 flat = display.GetPixels32()[0];
                Assert.AreEqual(128, flat.r, 1, "上向きの法線 (0, 0, 1) は (128, 128, 255) の色。");
                Assert.AreEqual(255, flat.b, 1);
                Assert.AreEqual(new Color32(255, 0, 0, 255), heatmap.GetPixels32()[0], "90 度の違いは赤。");
            }
            finally
            {
                UnityEngine.Object.DestroyImmediate(display);
                UnityEngine.Object.DestroyImmediate(heatmap);
            }
        }

        // --- 補助 ---

        private static void AssertVector(DecodedNormals normals, int index, float x, float y, float z, double tolerance)
        {
            Assert.IsTrue(normals.IsValid[index]);
            Assert.AreEqual(x, normals.Vectors[index * 3], tolerance, "x");
            Assert.AreEqual(y, normals.Vectors[(index * 3) + 1], tolerance, "y");
            Assert.AreEqual(z, normals.Vectors[(index * 3) + 2], tolerance, "z");
        }

        private static DecodedNormals CreateNormals(int width, int height, Func<int, int, Vector3> normal)
        {
            int count = width * height;
            float[] vectors = new float[count * 3];
            bool[] isValid = new bool[count];
            int invalid = 0;
            for (int y = 0; y < height; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    int i = (y * width) + x;
                    Vector3 n = normal(x, y);
                    if (n == Vector3.zero)
                    {
                        invalid++;
                        continue;
                    }

                    n.Normalize();
                    isValid[i] = true;
                    vectors[i * 3] = n.x;
                    vectors[(i * 3) + 1] = n.y;
                    vectors[(i * 3) + 2] = n.z;
                }
            }

            return new DecodedNormals(width, height, vectors, isValid, invalid);
        }

        private static MipNormalMetrics NormalMip(int level, int size, double mean, double p95, double p99, double tile)
        {
            return new MipNormalMetrics
            {
                MipLevel = level,
                Width = size,
                Height = size,
                MeanAngle = mean,
                P95Angle = p95,
                P99Angle = p99,
                MaxAngle = p99,
                TileSize = 64,
                MaxTileMeanAngle = tile,
            };
        }

        private static CandidateMetrics Normal(params MipNormalMetrics[] mips)
        {
            CandidateMetrics metrics = new CandidateMetrics { Status = CandidateEvaluationStatus.Evaluated, Usage = TextureUsage.NormalMap };
            metrics.NormalMips.AddRange(mips);
            return metrics;
        }

        private static MipChannelMetrics ChannelMip(int level, int size, double mae, double p99, double tile)
        {
            MipChannelMetrics mip = new MipChannelMetrics { MipLevel = level, Width = size, Height = size, TileSize = 64 };
            for (int c = 0; c < ChannelMetrics.ChannelCount; c++)
            {
                mip.Channels.Add(new ChannelErrorMetrics { Channel = c, Mae = mae, P95 = p99, P99 = p99, Max = p99, MaxTileMae = tile });
            }

            return mip;
        }

        private static CandidateMetrics Channels(params MipChannelMetrics[] mips)
        {
            CandidateMetrics metrics = new CandidateMetrics { Status = CandidateEvaluationStatus.Evaluated, Usage = TextureUsage.LinearData };
            metrics.ChannelMips.AddRange(mips);
            return metrics;
        }

        private static CandidateMetrics RoundTrip(CandidateMetrics metrics)
        {
            string json = JsonUtility.ToJson(CacheConverter.ToCache(metrics));
            Assert.IsTrue(CacheConverter.TryFromCache(JsonUtility.FromJson<CacheCandidate>(json), out CandidateMetrics restored));
            return restored;
        }
    }
}
