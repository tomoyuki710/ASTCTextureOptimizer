using System;
using System.Collections.Generic;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    public enum PreviewSource
    {
        /// <summary>非圧縮参照（Android を RGBA32 に明示したインポート結果）。</summary>
        Reference,

        /// <summary>現行の Android 設定のインポート結果。</summary>
        Current,

        /// <summary>候補（ASTC 形式 + Quality）のインポート結果。</summary>
        Candidate,
    }

    /// <summary>比較ペインに表示する対象。</summary>
    public readonly struct PreviewTarget : IEquatable<PreviewTarget>
    {
        public PreviewTarget(PreviewSource source, CompressionCandidate candidate = default)
        {
            Source = source;
            Candidate = candidate;
        }

        public PreviewSource Source { get; }

        /// <summary>Source が Candidate のときのみ有効。</summary>
        public CompressionCandidate Candidate { get; }

        /// <summary>内部のキー（言語によらず一意。表示用テクスチャの目印などに使う）。</summary>
        public string Key
        {
            get
            {
                switch (Source)
                {
                    case PreviewSource.Reference:
                        return "Reference";
                    case PreviewSource.Current:
                        return "Current";
                    default:
                        return Candidate.Name;
                }
            }
        }

        /// <summary>
        /// 画面に出す名前（今の言語）。候補は形式だけ（例: ASTC_8x8）。解析・比較は常に Best なので圧縮 Quality は書かない。
        /// 内部のキーには一意な <see cref="Key"/> を使う。
        /// </summary>
        public string DisplayName
        {
            get
            {
                switch (Source)
                {
                    case PreviewSource.Reference:
                        return Loc.T("参照（非圧縮）", "Reference (uncompressed)");
                    case PreviewSource.Current:
                        return Loc.T("現行", "Current");
                    default:
                        return Candidate.Format.Name;
                }
            }
        }

        public bool Equals(PreviewTarget other)
        {
            return Source == other.Source && (Source != PreviewSource.Candidate || Candidate.Equals(other.Candidate));
        }

        public override bool Equals(object obj)
        {
            return obj is PreviewTarget other && Equals(other);
        }

        public override int GetHashCode()
        {
            return Source == PreviewSource.Candidate ? Candidate.GetHashCode() : (int)Source;
        }
    }

    /// <summary>
    /// 実際の Android インポート結果の生データ（全 mip）。mip の復号は要求されたときに 1 度だけ行い、結果を保持する。
    /// 永続化しない（メモリ内のみ）。
    /// </summary>
    public sealed class PreviewImage
    {
        private readonly byte[][] _rawMips;
        private readonly Dictionary<int, DecodedMip> _decodedMips = new Dictionary<int, DecodedMip>();

        public PreviewImage(PreviewTarget target, int width, int height, TextureFormat format, bool isSrgb, byte[][] rawMips)
        {
            Target = target;
            Width = width;
            Height = height;
            Format = format;
            IsSrgb = isSrgb;
            _rawMips = rawMips;
        }

        public PreviewTarget Target { get; }

        /// <summary>mip 0 の実効寸法。</summary>
        public int Width { get; }

        public int Height { get; }

        public int MipCount => _rawMips.Length;

        public TextureFormat Format { get; }

        public bool IsSrgb { get; }

        public long PayloadBytes
        {
            get
            {
                long total = 0;
                foreach (byte[] mip in _rawMips)
                {
                    total += mip.LongLength;
                }

                return total;
            }
        }

        public bool IsDecoded(int mipLevel)
        {
            return _decodedMips.ContainsKey(mipLevel);
        }

        /// <param name="onDecode">実際に復号したときだけ呼ばれる（呼び出し回数の計測用）。</param>
        public DecodedMip GetMip(int mipLevel, Action onDecode)
        {
            if (_decodedMips.TryGetValue(mipLevel, out DecodedMip cached))
            {
                return cached;
            }

            int width = AstcMemoryEstimator.GetMipWidth(Width, mipLevel);
            int height = AstcMemoryEstimator.GetMipHeight(Height, mipLevel);
            DecodedMip decoded = Format == TextureFormat.RGBA32
                ? new DecodedMip(width, height, (byte[])_rawMips[mipLevel].Clone())
                : TextureDecodeBackend.DecodeRawMip(_rawMips[mipLevel], width, height, Format, IsSrgb);
            onDecode?.Invoke();
            _decodedMips[mipLevel] = decoded;
            return decoded;
        }
    }
}
