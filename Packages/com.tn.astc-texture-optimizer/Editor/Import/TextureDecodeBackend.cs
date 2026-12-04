using System;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 復号済みの 1 mip（RGBA 各 8bit、行は Unity の規約どおり下から上）。
    /// sRGB テクスチャは sRGB エンコード値、Linear テクスチャは格納値そのもの。
    /// </summary>
    public sealed class DecodedMip
    {
        public DecodedMip(int width, int height, byte[] rgba32)
        {
            if (rgba32 == null || rgba32.Length != width * height * 4)
            {
                throw new ArgumentException("rgba32 length does not match width * height * 4.", nameof(rgba32));
            }

            Width = width;
            Height = height;
            Rgba32 = rgba32;
        }

        /// <summary>HDR の値（RGBA の float、リニア）を持つ mip。このとき <see cref="Rgba32"/> は null。</summary>
        public DecodedMip(int width, int height, float[] hdr)
        {
            if (hdr == null || hdr.Length != width * height * 4)
            {
                throw new ArgumentException("hdr length does not match width * height * 4.", nameof(hdr));
            }

            Width = width;
            Height = height;
            Hdr = hdr;
        }

        public int Width { get; }

        public int Height { get; }

        public byte[] Rgba32 { get; }

        /// <summary>HDR の素材のときだけ: HDR の値（RGBA、リニア。行は下から上）。それ以外は null。</summary>
        public float[] Hdr { get; }

        public bool IsHdr => Hdr != null;
    }

    /// <summary>
    /// インポート済みテクスチャの mip を RGBA8 に復号する（仕様第5.3節）。
    /// 経路は複数用意し、PoC で相互に照合する。どの経路も Unity 内部のデコーダーを用いる。
    /// </summary>
    public static class TextureDecodeBackend
    {
        /// <summary>
        /// 非圧縮 RGBA32 の mip をそのまま取り出す（参照版用）。
        /// </summary>
        public static DecodedMip ReadUncompressedMip(Texture2D texture, int mipLevel)
        {
            if (texture.format != TextureFormat.RGBA32)
            {
                throw new InvalidOperationException(Loc.T($"RGBA32 ではありません: {texture.format}", $"Not RGBA32: {texture.format}"));
            }

            int width = AstcMemoryEstimator.GetMipWidth(texture.width, mipLevel);
            int height = AstcMemoryEstimator.GetMipHeight(texture.height, mipLevel);
            NativeArray<byte> data = texture.GetPixelData<byte>(mipLevel);
            return new DecodedMip(width, height, data.ToArray());
        }

        /// <summary>
        /// 経路 A（GPU readback）: 指定 mip の生バイトを同寸・mip なしの一時 Texture2D に読み込み、
        /// テクスチャと同じ色空間の 8bit RenderTexture に Blit して読み戻す。
        /// Editor の GPU が形式に非対応の場合、Unity がアップロード時に CPU で展開した結果となる。
        /// </summary>
        public static DecodedMip DecodeMipViaGpu(Texture2D texture, int mipLevel)
        {
            int width = AstcMemoryEstimator.GetMipWidth(texture.width, mipLevel);
            int height = AstcMemoryEstimator.GetMipHeight(texture.height, mipLevel);
            bool isSrgb = GraphicsFormatUtility.IsSRGBFormat(texture.graphicsFormat);
            byte[] raw = texture.GetPixelData<byte>(mipLevel).ToArray();
            return DecodeRawMip(raw, width, height, texture.format, isSrgb);
        }

        /// <summary>
        /// 非圧縮 RGBA32 の mip を取り出す（参照版用）。Cube は 6 面を横に並べた 1 枚にする。
        /// </summary>
        public static DecodedMip ReadUncompressedMip(ImportedTexture imported, int mipLevel)
        {
            if (imported.Format != TextureFormat.RGBA32)
            {
                throw new InvalidOperationException(Loc.T($"RGBA32 ではありません: {imported.Format}", $"Not RGBA32: {imported.Format}"));
            }

            return DecodeMipViaGpu(imported, mipLevel);
        }

        /// <summary>
        /// インポート結果の 1 mip を復号する（経路 A）。Cube は面ごとに復号して、6 面を横に並べた 1 枚にする。
        /// RGBA32 は復号せずにそのまま使う。
        /// </summary>
        public static DecodedMip DecodeMipViaGpu(ImportedTexture imported, int mipLevel)
        {
            int width = AstcMemoryEstimator.GetMipWidth(imported.Width, mipLevel);
            int height = AstcMemoryEstimator.GetMipHeight(imported.Height, mipLevel);
            return DecodeRawFaces(imported.GetRawMip(mipLevel), width, height, imported.FaceCount, imported.Format, imported.IsSrgb);
        }

        /// <summary>
        /// 1 mip 分の生バイト（全面を連結したもの）を復号する。面が 2 つ以上なら、面の順に左から右へ並べた
        /// 1 枚（幅は 面の幅 × 面の数）にする。RGBA32 は復号せずにそのまま使う（面が 1 つなら raw をそのまま持つ）。
        /// Cube の面のデータは行が上から下の順なので、並べるときに行を反転して、2D と同じ「下から上」にそろえる。
        /// </summary>
        public static DecodedMip DecodeRawFaces(byte[] raw, int faceWidth, int faceHeight, int faceCount, TextureFormat format, bool isSrgb)
        {
            bool isUncompressed = format == TextureFormat.RGBA32;
            if (faceCount == 1)
            {
                return isUncompressed ? new DecodedMip(faceWidth, faceHeight, raw) : DecodeRawMip(raw, faceWidth, faceHeight, format, isSrgb);
            }

            int faceBytes = raw.Length / faceCount;
            int rowBytes = faceWidth * 4;
            byte[] combined = new byte[rowBytes * faceCount * faceHeight];
            byte[] faceRaw = new byte[faceBytes];
            for (int face = 0; face < faceCount; face++)
            {
                Buffer.BlockCopy(raw, face * faceBytes, faceRaw, 0, faceBytes);
                byte[] rgba = isUncompressed ? faceRaw : DecodeRawMip(faceRaw, faceWidth, faceHeight, format, isSrgb).Rgba32;
                for (int y = 0; y < faceHeight; y++)
                {
                    int destinationRow = faceHeight - 1 - y;
                    Buffer.BlockCopy(rgba, y * rowBytes, combined, ((destinationRow * faceCount) + face) * rowBytes, rowBytes);
                }
            }

            return new DecodedMip(faceWidth * faceCount, faceHeight, combined);
        }

        /// <summary>
        /// HDR の素材の 1 mip を、HDR の値（<see cref="DecodedMip.Hdr"/>）に戻す。Cube は 6 面を横に並べた 1 枚にする。
        /// </summary>
        public static DecodedMip DecodeHdrMip(ImportedTexture imported, int mipLevel)
        {
            int width = AstcMemoryEstimator.GetMipWidth(imported.Width, mipLevel);
            int height = AstcMemoryEstimator.GetMipHeight(imported.Height, mipLevel);
            return DecodeRawFacesHdr(imported.GetRawMip(mipLevel), width, height, imported.FaceCount, imported.Format, imported.IsSrgb);
        }

        /// <summary>
        /// 1 mip 分の生バイト（全面を連結したもの）を、HDR の値に戻す。並べ方は <see cref="DecodeRawFaces"/> と同じ。
        /// 浮動小数点の形式（ASTC HDR、RGBAHalf、RGBAFloat）は、浮動小数点の RenderTexture に Blit して読む。
        /// それ以外（ASTC の LDR、RGBA32）は RGBM で符号化されているものとして、8 ビットに復号してから式で戻す。
        /// </summary>
        public static DecodedMip DecodeRawFacesHdr(byte[] raw, int faceWidth, int faceHeight, int faceCount, TextureFormat format, bool isSrgb)
        {
            if (!IsFloatFormat(format))
            {
                DecodedMip stored = DecodeRawFaces(raw, faceWidth, faceHeight, faceCount, format, isSrgb);
                return new DecodedMip(stored.Width, stored.Height, HdrExposure.DecodeRgbm(stored.Rgba32));
            }

            int faceBytes = raw.Length / faceCount;
            int rowFloats = faceWidth * 4;
            float[] combined = faceCount == 1 ? null : new float[rowFloats * faceCount * faceHeight];
            byte[] faceRaw = faceCount == 1 ? raw : new byte[faceBytes];
            for (int face = 0; face < faceCount; face++)
            {
                if (faceCount > 1)
                {
                    Buffer.BlockCopy(raw, face * faceBytes, faceRaw, 0, faceBytes);
                }

                float[] rgba = DecodeRawMipFloat(faceRaw, faceWidth, faceHeight, format);
                if (faceCount == 1)
                {
                    return new DecodedMip(faceWidth, faceHeight, rgba);
                }

                for (int y = 0; y < faceHeight; y++)
                {
                    // Cube の面は行が上から下なので、2D と同じ「下から上」にそろえる。
                    int destinationRow = faceHeight - 1 - y;
                    Array.Copy(rgba, y * rowFloats, combined, ((destinationRow * faceCount) + face) * rowFloats, rowFloats);
                }
            }

            return new DecodedMip(faceWidth * faceCount, faceHeight, combined);
        }

        /// <summary>値が浮動小数点で入る形式か（RGBM ではなく、HDR の値がそのまま入っている）。</summary>
        public static bool IsFloatFormat(TextureFormat format)
        {
            bool isAstcHdr = AstcBlockFormat.TryFromTextureFormat(format, out AstcBlockFormat astc) && astc.IsHdr;
            return isAstcHdr || format == TextureFormat.RGBAHalf || format == TextureFormat.RGBAFloat;
        }

        /// <summary>1 面・1 mip 分の生バイトを、浮動小数点の RenderTexture に Blit して読み戻す（RGBA、リニア）。</summary>
        private static float[] DecodeRawMipFloat(byte[] raw, int width, int height, TextureFormat format)
        {
            Texture2D temporary = new Texture2D(width, height, format, false, true);
            RenderTextureDescriptor descriptor = new RenderTextureDescriptor(width, height, GraphicsFormat.R32G32B32A32_SFloat, 0)
            {
                useMipMap = false,
                autoGenerateMips = false,
                msaaSamples = 1,
            };
            RenderTexture renderTexture = RenderTexture.GetTemporary(descriptor);
            RenderTexture previous = RenderTexture.active;
            Texture2D readback = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true);
            try
            {
                temporary.filterMode = FilterMode.Point;
                temporary.wrapMode = TextureWrapMode.Clamp;
                temporary.LoadRawTextureData(raw);
                temporary.Apply(false, false);
                Graphics.Blit(temporary, renderTexture);
                RenderTexture.active = renderTexture;
                readback.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                readback.Apply(false, false);
                return readback.GetPixelData<float>(0).ToArray();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(renderTexture);
                Object.DestroyImmediate(readback);
                Object.DestroyImmediate(temporary);
            }
        }

        /// <summary>
        /// 経路 A の本体: 1 mip 分の生バイト（圧縮形式のまま）を復号する。
        /// インポート結果の生バイトを保持しておけば、再インポート後でも任意の mip を復号できる。
        /// </summary>
        public static DecodedMip DecodeRawMip(byte[] raw, int width, int height, TextureFormat format, bool isSrgb)
        {
            Texture2D temporary = new Texture2D(width, height, format, false, !isSrgb);
            try
            {
                temporary.filterMode = FilterMode.Point;
                temporary.wrapMode = TextureWrapMode.Clamp;
                temporary.LoadRawTextureData(raw);
                temporary.Apply(false, false);
                return BlitAndRead(temporary, width, height, isSrgb);
            }
            finally
            {
                Object.DestroyImmediate(temporary);
            }
        }

        /// <summary>
        /// 経路 B（CPU）: GetPixels32(mip)。Unity が該当形式を CPU で展開できない場合は例外。
        /// </summary>
        public static DecodedMip DecodeMipViaCpu(Texture2D texture, int mipLevel)
        {
            int width = AstcMemoryEstimator.GetMipWidth(texture.width, mipLevel);
            int height = AstcMemoryEstimator.GetMipHeight(texture.height, mipLevel);
            Color32[] pixels = texture.GetPixels32(mipLevel);
            if (pixels.Length != width * height)
            {
                throw new InvalidOperationException(Loc.T(
                    $"GetPixels32 の要素数が想定と異なります: {pixels.Length} != {width * height}",
                    $"The element count of GetPixels32 differs from the expected one: {pixels.Length} != {width * height}"));
            }

            byte[] rgba = new byte[pixels.Length * 4];
            for (int i = 0; i < pixels.Length; i++)
            {
                rgba[i * 4] = pixels[i].r;
                rgba[(i * 4) + 1] = pixels[i].g;
                rgba[(i * 4) + 2] = pixels[i].b;
                rgba[(i * 4) + 3] = pixels[i].a;
            }

            return new DecodedMip(width, height, rgba);
        }

        /// <summary>
        /// 経路 C（GPU、インポート済みテクスチャを直接 Blit）: mip 0 のみ。
        /// 非 readable のテクスチャにも使えるため、isReadable の影響確認に用いる。
        /// </summary>
        public static DecodedMip DecodeMip0ViaDirectBlit(Texture2D texture)
        {
            bool isSrgb = GraphicsFormatUtility.IsSRGBFormat(texture.graphicsFormat);
            return BlitAndRead(texture, texture.width, texture.height, isSrgb);
        }

        private static DecodedMip BlitAndRead(Texture source, int width, int height, bool isSrgb)
        {
            GraphicsFormat targetFormat = isSrgb ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R8G8B8A8_UNorm;
            RenderTextureDescriptor descriptor = new RenderTextureDescriptor(width, height, targetFormat, 0)
            {
                useMipMap = false,
                autoGenerateMips = false,
                msaaSamples = 1,
            };

            RenderTexture renderTexture = RenderTexture.GetTemporary(descriptor);
            RenderTexture previous = RenderTexture.active;
            Texture2D readback = new Texture2D(width, height, targetFormat, TextureCreationFlags.None);
            try
            {
                Graphics.Blit(source, renderTexture);
                RenderTexture.active = renderTexture;
                readback.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                readback.Apply(false, false);
                byte[] rgba = readback.GetPixelData<byte>(0).ToArray();
                return new DecodedMip(width, height, rgba);
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(renderTexture);
                Object.DestroyImmediate(readback);
            }
        }
    }
}
