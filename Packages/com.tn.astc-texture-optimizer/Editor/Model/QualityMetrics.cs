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
        public string FailureReason;
        public TextureUsage Usage;

        /// <summary>Color 用途の mip 別指標。</summary>
        public List<MipColorMetrics> ColorMips = new List<MipColorMetrics>();

        /// <summary>ColorWithAlpha 用途の mip 別指標。</summary>
        public List<MipAlphaMetrics> AlphaMips = new List<MipAlphaMetrics>();

        public int MipCount => Usage == TextureUsage.ColorWithAlpha ? AlphaMips.Count : ColorMips.Count;

        public static CandidateMetrics CreateFailed(CompressionCandidate candidate, long payloadBytes, TextureUsage usage, string reason)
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
        public static CandidateMetrics CreateMissing(CompressionCandidate candidate, long payloadBytes, TextureUsage usage, string reason)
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
