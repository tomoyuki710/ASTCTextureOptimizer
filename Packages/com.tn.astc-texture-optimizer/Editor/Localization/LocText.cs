using System;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 日本語と英語の両方を持つ文言。表示するときに今の言語（<see cref="Loc.IsEnglish"/>）の方を使う。
    /// 解析の結果の理由のように、作った後も残る文言に使う（言語を切り替えたら、作り直さずにすぐ新しい言語で見える）。
    /// 文字列との間は暗黙に変換できる。文字列から作ると、両方の言語に同じ文字列が入る（ファイル名・形式名など、訳さない文字列用）。
    /// 文字列への変換は今の言語の方を返すので、変換した後の文字列は言語を切り替えても変わらない。残す文言は LocText のまま持つこと。
    /// </summary>
    public sealed class LocText : IEquatable<LocText>
    {
        public LocText(string ja, string en)
        {
            Ja = ja ?? string.Empty;
            En = en ?? string.Empty;
        }

        public string Ja { get; }

        public string En { get; }

        public static implicit operator LocText(string text)
        {
            return text == null ? null : new LocText(text, text);
        }

        public static implicit operator string(LocText text)
        {
            return text?.ToString();
        }

        /// <summary>言語ごとにつなげる（どちらかが null なら、もう一方をそのまま返す）。</summary>
        public static LocText operator +(LocText left, LocText right)
        {
            if (left is null)
            {
                return right;
            }

            if (right is null)
            {
                return left;
            }

            return new LocText(left.Ja + right.Ja, left.En + right.En);
        }

        /// <summary>言語ごとに区切り文字でつなげる。</summary>
        public static LocText Join(LocText separator, System.Collections.Generic.IEnumerable<LocText> parts)
        {
            LocText result = null;
            foreach (LocText part in parts)
            {
                result = result is null ? part : result + separator + part;
            }

            return result ?? new LocText(string.Empty, string.Empty);
        }

        public override string ToString()
        {
            return Loc.IsEnglish ? En : Ja;
        }

        public bool Equals(LocText other)
        {
            return !(other is null) && Ja == other.Ja && En == other.En;
        }

        public override bool Equals(object obj)
        {
            return obj is LocText other && Equals(other);
        }

        public override int GetHashCode()
        {
            return (Ja.GetHashCode() * 397) ^ En.GetHashCode();
        }
    }
}
