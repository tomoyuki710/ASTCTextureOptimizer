using System;
using System.Collections.Generic;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// キャッシュファイル（GUID ごとに 1 ファイル、仕様第10.2節）。JsonUtility で読み書きするため、
    /// 値の無い数値は has フラグで表し、NaN / Infinity は書かない。
    /// </summary>
    [Serializable]
    public sealed class CacheFile
    {
        public const int CurrentSchemaVersion = 1;

        public int schemaVersion = CurrentSchemaVersion;
        public string guid;
        public List<CacheSource> sources = new List<CacheSource>();
    }

    /// <summary>同じ入力指紋に属する情報（現行の状態と候補の測定値）。</summary>
    [Serializable]
    public sealed class CacheSource
    {
        public string sourceFingerprint;

        // 現行の実インポート結果（インポートせずに結果を組み立てるために使う）。
        public string currentFormat;
        public int currentQuality;
        public bool isCurrentAstc;
        public int width;
        public int height;
        public int mipCount;

        /// <summary>面の数（Cube は 6）。この項目が無い古いファイルでは 0 になり、1 として扱う。</summary>
        public int faceCount;

        /// <summary>HDR の素材だけ: 露出の範囲（EV、昇順、1 EV ごと）。</summary>
        public int[] hdrExposures;
        public bool isSrgb;
        public string usage;

        /// <summary>
        /// 現行の Android format / quality 設定の署名（入力指紋からは除外している部分）。
        /// これが一致するときだけ現行の結果（current* と baseline）を再利用する（仕様第10.3節）。
        /// </summary>
        public string currentSignature;

        /// <summary>現行の指標。JsonUtility は null を書けないため hasBaseline で有無を表す。</summary>
        public bool hasBaseline;
        public CacheCandidate baseline = new CacheCandidate();

        public List<CacheCandidate> candidates = new List<CacheCandidate>();
    }

    [Serializable]
    public sealed class CacheCandidate
    {
        public string format;
        public int quality;
        public long payloadBytes;
        public string usage;
        public List<CacheColorMip> colorMips = new List<CacheColorMip>();
        public List<CacheAlphaMip> alphaMips = new List<CacheAlphaMip>();

        /// <summary>NormalMap 用途の mip 別指標（Phase 5 で追加。古いファイルでは空）。</summary>
        public List<CacheNormalMip> normalMips = new List<CacheNormalMip>();

        /// <summary>LinearData 用途の mip 別指標（Phase 5 で追加。古いファイルでは空）。</summary>
        public List<CacheChannelMip> channelMips = new List<CacheChannelMip>();
    }

    [Serializable]
    public sealed class CacheNormalMip
    {
        public int mipLevel;
        public int width;
        public int height;
        public double meanAngle;
        public double p95Angle;
        public double p99Angle;
        public double maxAngle;
        public int invalidPixelCount;
        public int tileSize;
        public bool hasMaxTileMeanAngle;
        public double maxTileMeanAngle;
        public int worstTileX;
        public int worstTileY;
    }

    [Serializable]
    public sealed class CacheChannelMip
    {
        public int mipLevel;
        public int width;
        public int height;
        public int tileSize;
        public int worstTileX;
        public int worstTileY;
        public List<CacheChannel> channels = new List<CacheChannel>();
    }

    [Serializable]
    public sealed class CacheChannel
    {
        public int channel;
        public double mae;
        public double p95;
        public double p99;
        public double max;
        public bool hasMaxTileMae;
        public double maxTileMae;
        public bool isBinary;
        public double mismatchRate;
    }

    [Serializable]
    public sealed class CacheColorMip
    {
        public int mipLevel;
        public int width;
        public int height;
        public double meanDeltaE;
        public double p95DeltaE;
        public double p99DeltaE;
        public double maxDeltaE;
        public bool isExactMatch;
        public double psnr;
        public bool hasSsim;
        public double ssim;
        public int ssimWindow;
        public int tileSize;
        public bool hasMinTileSsim;
        public double minTileSsim;
        public bool hasMaxTileMeanDeltaE;
        public double maxTileMeanDeltaE;
        public int worstTileX;
        public int worstTileY;

        /// <summary>HDR の素材だけ: 一番悪かった露出（EV）。</summary>
        public int worstExposure;
        public int highEdgeTileCount;
        public bool hasHighEdgeMinTileSsim;
        public double highEdgeMinTileSsim;
        public bool hasHighEdgeMaxTileMeanDeltaE;
        public double highEdgeMaxTileMeanDeltaE;
    }

    [Serializable]
    public sealed class CacheAlphaMip
    {
        public int mipLevel;
        public int width;
        public int height;
        public double alphaMae;
        public double alphaP95;
        public double alphaP99;
        public double alphaMax;
        public bool hasMaxTileAlphaMae;
        public double maxTileAlphaMae;
        public List<CacheCutoff> cutoffs = new List<CacheCutoff>();
        public List<CacheComposite> composites = new List<CacheComposite>();
    }

    [Serializable]
    public sealed class CacheCutoff
    {
        public double cutoff;
        public double mismatchRate;
        public double areaDifferencePp;
        public double referenceOpaqueRate;
    }

    [Serializable]
    public sealed class CacheComposite
    {
        public string background;
        public CacheColorMip color;
    }
}
