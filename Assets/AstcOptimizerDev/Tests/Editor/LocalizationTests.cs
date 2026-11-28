using AstcTextureOptimizer.Editor;
using NUnit.Framework;
using UnityEngine;

namespace AstcOptimizerDev.Tests
{
    /// <summary>表示の言語の切り替え（Loc / LocText）と、英語の代表的な文言。</summary>
    public class LocalizationTests
    {
        [Test]
        public void Resolve_Auto_FollowsSystemLanguage()
        {
            Assert.AreEqual(UiLanguage.Japanese, Loc.Resolve(UiLanguage.Auto, SystemLanguage.Japanese));
            Assert.AreEqual(UiLanguage.English, Loc.Resolve(UiLanguage.Auto, SystemLanguage.English));
            Assert.AreEqual(UiLanguage.English, Loc.Resolve(UiLanguage.Auto, SystemLanguage.French), "日本語以外は英語");
        }

        [Test]
        public void Resolve_ExplicitSetting_IgnoresSystemLanguage()
        {
            Assert.AreEqual(UiLanguage.English, Loc.Resolve(UiLanguage.English, SystemLanguage.Japanese));
            Assert.AreEqual(UiLanguage.Japanese, Loc.Resolve(UiLanguage.Japanese, SystemLanguage.English));
        }

        [Test]
        public void LocText_FollowsLanguage_AfterItWasCreated()
        {
            LocText text = Loc.Text("理由", "Reason");
            LocText joined = text + "（ASTC_8x8）";

            Assert.AreEqual("理由", text.ToString());
            using (Loc.Override(UiLanguage.English))
            {
                Assert.AreEqual("Reason", text.ToString(), "作った後に言語を切り替えても、新しい言語で見える");
                Assert.AreEqual("Reason（ASTC_8x8）", joined.ToString(), "つなげた文言も言語ごとに保つ");
                Assert.AreEqual("English", Loc.T("日本語", "English"));
            }

            Assert.AreEqual("理由（ASTC_8x8）", joined.ToString());
        }

        [Test]
        public void LocText_FromString_IsSameInBothLanguages()
        {
            LocText text = "ASTC_6x6";
            Assert.AreEqual("ASTC_6x6", text.Ja);
            Assert.AreEqual("ASTC_6x6", text.En);
            Assert.AreEqual(Loc.Text("a", "b"), Loc.Text("a", "b"), "同じ文言は等しい");
        }

        [Test]
        public void JobState_WithoutEnglishField_FallsBackToJapanese()
        {
            AnalysisJobState old = JsonUtility.FromJson<AnalysisJobState>("{\"schemaVersion\":1,\"reason\":\"中断\"}");
            using (Loc.Override(UiLanguage.English))
            {
                Assert.AreEqual("中断", old.GetReason().ToString(), "英語の欄が無い古いファイルは日本語の欄を使う");
            }

            AnalysisJobState state = new AnalysisJobState();
            state.SetReason(Loc.Text("完了", "Completed"));
            AnalysisJobState loaded = JsonUtility.FromJson<AnalysisJobState>(JsonUtility.ToJson(state));
            Assert.AreEqual("完了", loaded.GetReason().ToString());
            using (Loc.Override(UiLanguage.English))
            {
                Assert.AreEqual("Completed", loaded.GetReason().ToString(), "保存した英語の欄を読める");
            }
        }

        [Test]
        public void Labels_AreEnglish_WhenEnglishIsSelected()
        {
            using (Loc.Override(UiLanguage.English))
            {
                Assert.AreEqual("Normal map", ComparisonLabels.GetUsageName(TextureUsage.NormalMap));
                Assert.AreEqual("Data (Linear)", ComparisonLabels.GetUsageName(TextureUsage.LinearData));
                Assert.AreEqual("Recommended", StatusBadge.GetLabel(OptimizationStatus.Recommend));
                Assert.AreEqual("Reference (uncompressed)", new PreviewTarget(PreviewSource.Reference).DisplayName);
            }

            Assert.AreEqual("法線マップ", ComparisonLabels.GetUsageName(TextureUsage.NormalMap));
            Assert.AreEqual("推奨", StatusBadge.GetLabel(OptimizationStatus.Recommend));
        }
    }
}
