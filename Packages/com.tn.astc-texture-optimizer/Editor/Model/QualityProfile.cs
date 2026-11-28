using System;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 測定に使うパラメータ（閾値ではない）。変更すると測定値そのものが変わるため、キャッシュの評価パラメータ署名に含める。
    /// </summary>
    [Serializable]
    public sealed class MetricsParameters
    {
        public const int EvaluatorVersion = 1;

        public int LargeTileSize = 64;
        public int LargeTileMinimumSide = 128;
        public int SmallTileSize = 32;
        public int SmallTileMinimumSide = 32;

        /// <summary>参照の輝度勾配（|dx| + |dy| のタイル平均）がこれ以上なら高エッジタイルとみなす。</summary>
        public double HighEdgeGradientThreshold = 0.1;

        /// <summary>アルファ合成の背景（sRGB 8bit 値）: 黒・白・中間灰。</summary>
        public byte[] CompositeBackgrounds = { 0, 255, 128 };

        /// <summary>cutoff 不明時に参考として計算する cutoff（判定には使わない）。</summary>
        public double[] InformationalCutoffs = { 0.5 };

        public static MetricsParameters CreateDefault()
        {
            return new MetricsParameters();
        }
    }

    /// <summary>
    /// 合否判定の閾値（仕様第6.7節の暫定 Strict）。UI/設定ファイルで変更できるようにする。
    /// 数学上の指標であり、知覚上の無劣化を保証する値ではない。
    /// </summary>
    [Serializable]
    public sealed class QualityProfile
    {
        public string ProfileId = "Strict";
        public int Version = 1;

        // 色
        public double ColorSsimMin = 0.98;
        public double ColorMeanDeltaEMax = 1.0;
        public double ColorP99DeltaEMax = 5.0;
        public double ColorTileSsimMin = 0.95;
        public double ColorSsimDropMax = 0.002;
        public double ColorP99IncreaseMax = 0.5;

        // アルファ（MAE/p99 は Mask の値を暫定流用）
        public double AlphaMaeMax = 0.01;
        public double AlphaP99Max = 0.05;
        public double AlphaP99IncreaseMax = 0.01;
        public double AlphaMismatchRateMax = 0.005;
        public double AlphaAreaDifferenceMaxPp = 0.5;

        // 小さい mip
        /// <summary>短辺がこれ未満の mip は絶対閾値を適用せず、現行比のみで判定する。</summary>
        public int AbsoluteThresholdMinimumSide = 8;
        public double SmallMipMeanDeltaEIncreaseMax = 0.5;

        public static QualityProfile CreateStrict()
        {
            return new QualityProfile();
        }

        /// <summary>
        /// Strict より緩い暫定値（未校正。2026-11-28 にユーザーが選んだ値）。
        /// 実画像 12 枚（現行はすべて Unity 既定の 6x6/Normal）で、6x6 → 8x8 の低下（全 mip の最悪で SSIM 低下 0.02〜0.10）の
        /// うち小さめのものが合格する範囲。保存済みの測定値で再判定すると 5/12 件が推奨になった（FloorTiles・PineBark・Rock・
        /// WoodPlanks → 8x8、Plaster → 12x12）。色の閾値は全 mip（短辺 8 以上）の最悪値に適用される。
        /// </summary>
        public static QualityProfile CreateStandard()
        {
            return new QualityProfile
            {
                ProfileId = "Standard",
                ColorSsimMin = 0.88,
                ColorMeanDeltaEMax = 3.5,
                ColorP99DeltaEMax = 12.0,
                ColorTileSsimMin = 0.85,
                ColorSsimDropMax = 0.08,
                ColorP99IncreaseMax = 3.0,
                AlphaMaeMax = 0.02,
                AlphaP99Max = 0.1,
                AlphaP99IncreaseMax = 0.03,
                AlphaMismatchRateMax = 0.01,
                AlphaAreaDifferenceMaxPp = 1.0,
                SmallMipMeanDeltaEIncreaseMax = 1.0,
            };
        }

        public static QualityProfile Create(QualityProfileKind kind)
        {
            return kind == QualityProfileKind.Strict ? CreateStrict() : CreateStandard();
        }
    }

    /// <summary>ウィンドウで選べる閾値の組。</summary>
    public enum QualityProfileKind
    {
        /// <summary>Strict より緩い暫定値（既定）。</summary>
        Standard,

        /// <summary>仕様第6.7節の暫定 Strict。</summary>
        Strict,
    }
}
