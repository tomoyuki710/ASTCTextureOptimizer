using System;
using AstcTextureOptimizer.Editor;
using NUnit.Framework;

namespace AstcOptimizerDev.Tests
{
    /// <summary>
    /// このテストの名前空間のすべてのテストを、日本語の表示で動かす（日本語の文言を確かめるテストがあるため）。
    /// 設定（EditorPrefs）は変えず、テストの間だけ上書きする。英語を確かめるテストは、自分の中で Loc.Override(English) を使う。
    /// </summary>
    [SetUpFixture]
    public class JapaneseLanguageSetUp
    {
        private IDisposable _override;

        [OneTimeSetUp]
        public void OneTimeSetUp()
        {
            _override = Loc.Override(UiLanguage.Japanese);
        }

        [OneTimeTearDown]
        public void OneTimeTearDown()
        {
            _override?.Dispose();
        }
    }
}
