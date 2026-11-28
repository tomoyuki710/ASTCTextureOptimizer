using System;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>表示の言語の設定。Auto は OS の言語に従う（日本語なら日本語、それ以外は英語）。</summary>
    public enum UiLanguage
    {
        Auto,
        Japanese,
        English,
    }

    /// <summary>
    /// 表示の言語（日本語・英語）の切り替え。文言は呼ぶ場所に両方の言語を並べて書く（<see cref="T"/> / <see cref="Text"/>）。
    /// 設定は EditorPrefs に保存する（この PC のすべてのプロジェクトで共通）。
    /// 解析の途中（別のスレッドを含む）からも呼ばれるので、設定と OS の言語は読み込み時に覚えておき、文言を選ぶときは EditorPrefs を読まない。
    /// </summary>
    public static class Loc
    {
        private const string PrefKey = "AstcTextureOptimizer.Language";

        private static UiLanguage _setting = UiLanguage.Auto;
        private static SystemLanguage _systemLanguage = SystemLanguage.Unknown;
        private static bool _isLoaded;

        /// <summary>テスト用の上書き（EditorPrefs は変えない）。null なら設定に従う。</summary>
        private static UiLanguage? _override;

        /// <summary>表示の言語が変わったとき（設定の変更・上書き）。ウィンドウはこれを受けて描き直す。</summary>
        public static event Action Changed;

        /// <summary>保存されている設定（Auto / 日本語 / English）。</summary>
        public static UiLanguage Setting
        {
            get
            {
                EnsureLoaded();
                return _setting;
            }
            set
            {
                EnsureLoaded();
                if (value == _setting)
                {
                    return;
                }

                _setting = value;
                EditorPrefs.SetInt(PrefKey, (int)value);
                Changed?.Invoke();
            }
        }

        /// <summary>今、英語で表示するか。</summary>
        public static bool IsEnglish
        {
            get
            {
                EnsureLoaded();
                return Resolve(_override ?? _setting, _systemLanguage) == UiLanguage.English;
            }
        }

        /// <summary>設定と OS の言語から、実際に使う言語（Japanese / English）を決める。</summary>
        public static UiLanguage Resolve(UiLanguage setting, SystemLanguage systemLanguage)
        {
            if (setting != UiLanguage.Auto)
            {
                return setting;
            }

            return systemLanguage == SystemLanguage.Japanese ? UiLanguage.Japanese : UiLanguage.English;
        }

        /// <summary>今の言語の文言を返す（その場で表示するだけの文言に使う）。</summary>
        public static string T(string ja, string en)
        {
            return IsEnglish ? en : ja;
        }

        /// <summary>
        /// 両方の言語を持つ文言を返す（解析の結果の理由など、作った後も残り、言語を切り替えたらすぐ新しい言語で見せたい文言に使う）。
        /// </summary>
        public static LocText Text(string ja, string en)
        {
            return new LocText(ja, en);
        }

        /// <summary>テスト用: 表示の言語を一時的に上書きする（Dispose で元に戻す）。EditorPrefs は変えない。</summary>
        public static IDisposable Override(UiLanguage language)
        {
            return new OverrideScope(language);
        }

        [InitializeOnLoadMethod]
        private static void Load()
        {
            _setting = (UiLanguage)EditorPrefs.GetInt(PrefKey, (int)UiLanguage.Auto);
            _systemLanguage = Application.systemLanguage;
            _isLoaded = true;
        }

        private static void EnsureLoaded()
        {
            if (!_isLoaded)
            {
                Load();
            }
        }

        private sealed class OverrideScope : IDisposable
        {
            private readonly UiLanguage? _previous;
            private bool _isDisposed;

            public OverrideScope(UiLanguage language)
            {
                _previous = _override;
                _override = language;
                Changed?.Invoke();
            }

            public void Dispose()
            {
                if (_isDisposed)
                {
                    return;
                }

                _isDisposed = true;
                _override = _previous;
                Changed?.Invoke();
            }
        }
    }
}
