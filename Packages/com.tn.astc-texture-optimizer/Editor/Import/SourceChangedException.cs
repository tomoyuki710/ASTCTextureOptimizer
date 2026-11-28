using System;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 解析中に元画像が変わった（入力指紋の計算後に作った作業コピーの内容が、指紋に使った内容と異なる）。
    /// そのテクスチャは何も保存せず、未解析（要再解析）として扱う。
    /// </summary>
    public sealed class SourceChangedException : Exception
    {
        public SourceChangedException(string assetPath)
            : this(assetPath, Loc.Text($"解析中に元画像が変わった: {assetPath}", $"The original image changed during analysis: {assetPath}"))
        {
        }

        private SourceChangedException(string assetPath, LocText text)
            : base(text.ToString())
        {
            AssetPath = assetPath;
            Text = text;
        }

        public string AssetPath { get; }

        /// <summary>両方の言語の文言（解析の結果の理由に残すときに使う）。</summary>
        public LocText Text { get; }
    }
}
