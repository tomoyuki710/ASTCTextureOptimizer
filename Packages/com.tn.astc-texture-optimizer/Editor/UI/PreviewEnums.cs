namespace AstcTextureOptimizer.Editor
{
    /// <summary>倍率の扱い。</summary>
    public enum PreviewZoomMode
    {
        /// <summary>両ペインに共通の倍率で画像全体を収める。</summary>
        Fit,

        /// <summary>1 テクセルあたりの物理ピクセル数を固定する（1 = 100% 原寸）。</summary>
        Fixed,
    }

    /// <summary>表示の補間方法（左右に同じ条件を適用する）。</summary>
    public enum PreviewFilter
    {
        Point,
        Bilinear,
    }

    /// <summary>表示するチャンネル。</summary>
    public enum PreviewChannel
    {
        Rgb,
        Red,
        Green,
        Blue,
        Alpha,

        /// <summary>法線マップを復号した法線（n×0.5+0.5 の色）。法線マップ以外では RGB と同じ。</summary>
        Normal,
    }

    /// <summary>アルファ付き画像を表示するときの背景。</summary>
    public enum PreviewBackground
    {
        Checker,
        Black,
        White,
        Gray,
    }

    /// <summary>比較ペインの並べ方。</summary>
    public enum PreviewLayout
    {
        /// <summary>左右に並べて表示する。</summary>
        SideBySide,

        /// <summary>1 つのペインで A と B を切り替えて表示する。</summary>
        Toggle,
    }
}
