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

        public int Width { get; }

        public int Height { get; }

        public byte[] Rgba32 { get; }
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
