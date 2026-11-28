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
    /// 合否判定の閾値。数学上の指標であり、知覚上の無劣化を保証する値ではない。
    /// フィールドの初期値（<c>new QualityProfile()</c>）は仕様第6.7節の暫定 Strict の値で、判定ロジックのテストの固定値として使う。
    /// ウィンドウで選べるのは <see cref="Create"/> の Strict / Standard / Loose（実画像で調整した値）。
    /// </summary>
    [Serializable]
    public sealed class QualityProfile
    {
        public string ProfileId = "SpecStrict";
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

        // 法線マップ（角度は度。仕様第6.7節の暫定 Strict。タイルの平均は仕様に数値が無いため仮の値）
        public double NormalMeanAngleMax = 2.0;
        public double NormalP95AngleMax = 5.0;
        public double NormalP99AngleMax = 10.0;
        public double NormalP95IncreaseMax = 1.0;
        public double NormalTileMeanAngleMax = 5.0;

        // データ用テクスチャ（各チャンネルの格納値の誤差、0..1。仕様第6.7節の暫定 Strict。タイルの MAE は仮の値）
        public double ChannelMaeMax = 0.01;
        public double ChannelP99Max = 0.05;
        public double ChannelP99IncreaseMax = 0.01;
        public double ChannelMismatchRateMax = 0.005;
        public double ChannelTileMaeMax = 0.03;

        /// <summary>
        /// true なら mip 0（原寸）だけで合否を判定する（2026-11-28 のユーザー判断。当面の既定）。
        /// 測定は従来どおり全 mip で行うので、false に戻せば保存済みの測定値で全 mip の判定に戻せる。
        /// </summary>
        public bool JudgeTopMipOnly = true;

        // 小さい mip
        /// <summary>短辺がこれ未満の mip は絶対閾値を適用せず、現行比のみで判定する。</summary>
        public int AbsoluteThresholdMinimumSide = 8;
        public double SmallMipMeanDeltaEIncreaseMax = 0.5;

        // 以下の 3 段階は、実画像 12 枚（現行はすべて Unity 既定の 6x6/Normal、mip 0 だけで判定）の測定値で調整した暫定値
        // （2026-11-28）。仕様第6.7節の値は実画像では 1 件も推奨が出ず、事実上使えなかったため。

        /// <summary>
        /// 厳しめ: 画質の落ち方が小さい素材だけを 1 段階（6x6 → 8x8）小さくする程度。
        /// 実画像では 3 件が 8x8 推奨（Plaster・WoodPlanks・Leaf）。SSIM の現行比低下 0.03 以下が主な条件。
        /// 法線マップとデータ用テクスチャ（Phase 5）は、厳しめを仕様第6.7節の値にし、標準・緩めは仮の値（実画像の目視で決め直す）。
        /// </summary>
        public static QualityProfile CreateStrict()
        {
            return new QualityProfile
            {
                ProfileId = "Strict",
                ColorSsimMin = 0.93,
                ColorMeanDeltaEMax = 2.5,
                ColorP99DeltaEMax = 10.0,
                ColorTileSsimMin = 0.89,
                ColorSsimDropMax = 0.03,
                ColorP99IncreaseMax = 1.5,
                AlphaMaeMax = 0.01,
                AlphaP99Max = 0.05,
                AlphaP99IncreaseMax = 0.015,
                AlphaMismatchRateMax = 0.005,
                AlphaAreaDifferenceMaxPp = 0.5,
                SmallMipMeanDeltaEIncreaseMax = 0.5,
                NormalMeanAngleMax = 2.0,
                NormalP95AngleMax = 5.0,
                NormalP99AngleMax = 10.0,
                NormalP95IncreaseMax = 1.0,
                NormalTileMeanAngleMax = 5.0,
                ChannelMaeMax = 0.01,
                ChannelP99Max = 0.05,
                ChannelP99IncreaseMax = 0.01,
                ChannelMismatchRateMax = 0.005,
                ChannelTileMaeMax = 0.03,
            };
        }

        /// <summary>
        /// 標準（既定）: 10x10・12x12 まで許す。2026-11-28 にユーザーが選んだ値。
        /// アルファの p99 の現行比増加は、目視で Leaf の 10x10 の縁の劣化が目立ち 8x8 がちょうどよいとの判断から
        /// 0.03 → 0.02 に締めた（Leaf の実測: 8x8 = 0.012、10x10 = 0.027）。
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
                AlphaP99IncreaseMax = 0.02,
                AlphaMismatchRateMax = 0.01,
                AlphaAreaDifferenceMaxPp = 1.0,
                SmallMipMeanDeltaEIncreaseMax = 1.0,
                NormalMeanAngleMax = 3.0,
                NormalP95AngleMax = 7.0,
                NormalP99AngleMax = 12.0,
                NormalP95IncreaseMax = 2.0,
                NormalTileMeanAngleMax = 7.0,
                ChannelMaeMax = 0.02,
                ChannelP99Max = 0.1,
                ChannelP99IncreaseMax = 0.02,
                ChannelMismatchRateMax = 0.01,
                ChannelTileMaeMax = 0.05,
            };
        }

        /// <summary>
        /// 緩め: Standard より少し緩い。容量を優先し、目に見える劣化をある程度許す。実画像では 10 件が推奨。
        /// アルファの p99 の現行比増加は、Leaf の 10x10 でも縁の劣化が目立ったとの目視の判断から 0.045 → 0.03 に締めた
        /// （Leaf の実測: 10x10 = 0.027、12x12 = 0.039）。
        /// </summary>
        public static QualityProfile CreateLoose()
        {
            return new QualityProfile
            {
                ProfileId = "Loose",
                ColorSsimMin = 0.85,
                ColorMeanDeltaEMax = 4.0,
                ColorP99DeltaEMax = 13.0,
                ColorTileSsimMin = 0.82,
                ColorSsimDropMax = 0.10,
                ColorP99IncreaseMax = 4.0,
                AlphaMaeMax = 0.03,
                AlphaP99Max = 0.15,
                AlphaP99IncreaseMax = 0.03,
                AlphaMismatchRateMax = 0.02,
                AlphaAreaDifferenceMaxPp = 2.0,
                SmallMipMeanDeltaEIncreaseMax = 1.5,
                NormalMeanAngleMax = 4.0,
                NormalP95AngleMax = 9.0,
                NormalP99AngleMax = 15.0,
                NormalP95IncreaseMax = 3.0,
                NormalTileMeanAngleMax = 9.0,
                ChannelMaeMax = 0.03,
                ChannelP99Max = 0.15,
                ChannelP99IncreaseMax = 0.03,
                ChannelMismatchRateMax = 0.02,
                ChannelTileMaeMax = 0.07,
            };
        }

        public static QualityProfile Create(QualityProfileKind kind)
        {
            switch (kind)
            {
                case QualityProfileKind.Strict:
                    return CreateStrict();
                case QualityProfileKind.Loose:
                    return CreateLoose();
                default:
                    return CreateStandard();
            }
        }
    }

    /// <summary>ウィンドウで選べる閾値の組（表示は宣言順。値はウィンドウの保存値と互換にするため固定）。</summary>
    public enum QualityProfileKind
    {
        /// <summary>厳しめ。</summary>
        Strict = 1,

        /// <summary>標準（既定）。</summary>
        Standard = 0,

        /// <summary>緩め。</summary>
        Loose = 2,
    }
}
