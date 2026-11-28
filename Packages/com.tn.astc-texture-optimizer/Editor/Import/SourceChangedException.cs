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
            : base($"解析中に元画像が変わった: {assetPath}")
        {
            AssetPath = assetPath;
        }

        public string AssetPath { get; }
    }
}
