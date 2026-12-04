using System.Collections.Generic;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>テクスチャの用途（評価器の選択に使う）。</summary>
    public enum TextureUsage
    {
        /// <summary>不透明の sRGB 色テクスチャ。</summary>
        Color,

        /// <summary>アルファ付きの sRGB 色テクスチャ。</summary>
        ColorWithAlpha,

        /// <summary>v1（現段階）の評価対象外。</summary>
        NotApplicable,

        /// <summary>法線マップ（textureType = NormalMap）。復号した法線の角度差で評価する（仕様第6.3節）。</summary>
        NormalMap,

        /// <summary>データ用テクスチャ（textureType = Default、sRGB オフ。マスクなど）。格納値をチャンネルごとに評価する（仕様第6.4節）。</summary>
        LinearData,

        /// <summary>
        /// HDR の色テクスチャ（.exr / .hdr。RGBM で符号化した ASTC か、ASTC HDR）。HDR の値に戻し、露出を数段階変えて
        /// 色の指標で測る（<see cref="HdrExposure"/>）。指標の入れ物は色と同じ（ColorMips）。
        /// </summary>
        HdrColor,
    }

    /// <summary>1 mip の法線の指標（参照 vs 対象。角度は度）。</summary>
    public sealed class MipNormalMetrics
    {
        public int MipLevel;
        public int Width;
        public int Height;

        public double MeanAngle;
        public double P95Angle;
        public double P99Angle;
        public double MaxAngle;

        /// <summary>復号できない（長さ 0 など）画素の数。角度の統計には含めない。</summary>
        public int InvalidPixelCount;

        /// <summary>局所タイルのサイズ。0 ならタイル評価なし。</summary>
        public int TileSize;
        public double? MaxTileMeanAngle;
        public int WorstTileX;
        public int WorstTileY;
    }

    /// <summary>1 チャンネルの指標（格納値の絶対誤差、0..1）。</summary>
    public sealed class ChannelErrorMetrics
    {
        /// <summary>0 = R、1 = G、2 = B、3 = A。</summary>
        public int Channel;

        public double Mae;
        public double P95;
        public double P99;
        public double Max;
        public double? MaxTileMae;

        /// <summary>参照のこのチャンネルが二値に近い（Metallic など）なら true。そのときだけ MismatchRate を使う。</summary>
        public bool IsBinary;

        /// <summary>0.5 を境にした分類が参照と異なる画素の割合（0..1）。</summary>
        public double MismatchRate;
    }

    /// <summary>1 mip のデータ用テクスチャの指標（仕様第6.4節）。</summary>
    public sealed class MipChannelMetrics
    {
        public int MipLevel;
        public int Width;
        public int Height;

        public List<ChannelErrorMetrics> Channels = new List<ChannelErrorMetrics>();

        /// <summary>局所タイルのサイズ。0 ならタイル評価なし。最悪タイルは全チャンネルのうち MAE が最大のもの。</summary>
        public int TileSize;
        public int WorstTileX;
        public int WorstTileY;
    }

    /// <summary>1 mip の色指標（参照 vs 対象）。閾値に依存しない測定値のみを持つ。</summary>
    public sealed class MipColorMetrics
    {
        public int MipLevel;
        public int Width;
        public int Height;

        public double MeanDeltaE;
        public double P95DeltaE;
        public double P99DeltaE;
        public double MaxDeltaE;

        /// <summary>完全一致なら true（PSNR = +inf。Psnr の値は使わない）。</summary>
        public bool IsExactMatch;
        public double Psnr;

        /// <summary>平均 SSIM。ウィンドウを確保できない小さな mip では null（適用不可）。</summary>
        public double? Ssim;
        public int SsimWindow;

        /// <summary>局所タイルのサイズ。0 ならタイル評価なし。</summary>
        public int TileSize;
        public double? MinTileSsim;
        public double? MaxTileMeanDeltaE;
        public int WorstTileX;
        public int WorstTileY;

        /// <summary>
        /// HDR の素材だけ: 一番悪かった露出（EV）。値は全部の露出の中の最悪値で、<see cref="WorstTileX"/> と
        /// <see cref="WorstTileY"/> はこの露出での場所。HDR 以外では 0 のまま使わない。
        /// </summary>
        public int WorstExposure;

        /// <summary>参照の勾配が強い（文字・細線・エッジ）タイルの数と、その中の最悪値。</summary>
        public int HighEdgeTileCount;
        public double? HighEdgeMinTileSsim;
        public double? HighEdgeMaxTileMeanDeltaE;
    }

    /// <summary>cutoff 1 つ分の分類指標。</summary>
    public sealed class CutoffMetrics
    {
        public double Cutoff;

        /// <summary>参照と対象で不透明/透明の分類が異なる画素の割合（0..1）。</summary>
        public double MismatchRate;

        /// <summary>不透明面積の絶対差（percentage point）。</summary>
        public double AreaDifferencePp;

        public double ReferenceOpaqueRate;
    }

    /// <summary>背景 1 色に合成した結果の色指標。</summary>
    public sealed class CompositeMetrics
    {
        public string Background;
        public MipColorMetrics Color;
    }

    /// <summary>1 mip のアルファ指標（仕様第6.5節）。</summary>
    public sealed class MipAlphaMetrics
    {
        public int MipLevel;
        public int Width;
        public int Height;

        public double AlphaMae;
        public double AlphaP95;
        public double AlphaP99;
        public double AlphaMax;
        public double? MaxTileAlphaMae;

        public List<CutoffMetrics> Cutoffs = new List<CutoffMetrics>();
        public List<CompositeMetrics> Composites = new List<CompositeMetrics>();
    }

    public enum CandidateEvaluationStatus
    {
        Evaluated,
        Failed,

        /// <summary>保存済みの測定値が無い（再判定で使用）。未評価として扱い、合格にしない。</summary>
        Missing,
    }

    /// <summary>候補 1 つの全 mip の測定値（仕様第10.2節の CandidateMetrics に相当）。</summary>
    public sealed class CandidateMetrics
    {
        public CompressionCandidate Candidate;
        public long PayloadBytes;
        public CandidateEvaluationStatus Status;
        public LocText FailureReason;
        public TextureUsage Usage;

        /// <summary>Color 用途の mip 別指標。</summary>
        public List<MipColorMetrics> ColorMips = new List<MipColorMetrics>();

        /// <summary>ColorWithAlpha 用途の mip 別指標。</summary>
        public List<MipAlphaMetrics> AlphaMips = new List<MipAlphaMetrics>();

        /// <summary>NormalMap 用途の mip 別指標。</summary>
        public List<MipNormalMetrics> NormalMips = new List<MipNormalMetrics>();

        /// <summary>LinearData 用途の mip 別指標。</summary>
        public List<MipChannelMetrics> ChannelMips = new List<MipChannelMetrics>();

        public int MipCount
        {
            get
            {
                switch (Usage)
                {
                    case TextureUsage.ColorWithAlpha:
                        return AlphaMips.Count;
                    case TextureUsage.NormalMap:
                        return NormalMips.Count;
                    case TextureUsage.LinearData:
                        return ChannelMips.Count;
                    default:
                        return ColorMips.Count;
                }
            }
        }

        public static CandidateMetrics CreateFailed(CompressionCandidate candidate, long payloadBytes, TextureUsage usage, LocText reason)
        {
            return new CandidateMetrics
            {
                Candidate = candidate,
                PayloadBytes = payloadBytes,
                Status = CandidateEvaluationStatus.Failed,
                FailureReason = reason,
                Usage = usage,
            };
        }

        /// <summary>保存済みの測定値が無い候補（再判定で使用）。理由は FailureReason に入れる。</summary>
        public static CandidateMetrics CreateMissing(CompressionCandidate candidate, long payloadBytes, TextureUsage usage, LocText reason)
        {
            return new CandidateMetrics
            {
                Candidate = candidate,
                PayloadBytes = payloadBytes,
                Status = CandidateEvaluationStatus.Missing,
                FailureReason = reason,
                Usage = usage,
            };
        }
    }
}
