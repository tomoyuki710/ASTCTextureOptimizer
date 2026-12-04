using System;
using Unity.Collections;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 2D のテクスチャ（1 面）と Cube のテクスチャ（6 面）を、同じ手順で読むためのヘルパー。
    /// 面の順は <see cref="CubeFaces"/> のとおり（+X、-X、+Y、-Y、+Z、-Z）。
    /// </summary>
    public static class TextureFaces
    {
        public const int CubeFaceCount = 6;

        private static readonly CubemapFace[] CubeFaces =
        {
            CubemapFace.PositiveX, CubemapFace.NegativeX, CubemapFace.PositiveY,
            CubemapFace.NegativeY, CubemapFace.PositiveZ, CubemapFace.NegativeZ,
        };

        /// <summary>インポート結果のメインのテクスチャ（Texture2D か Cubemap）。それ以外なら null。</summary>
        public static Texture Load(string assetPath)
        {
            Texture texture = AssetDatabase.LoadAssetAtPath<Texture>(assetPath);
            return texture is Texture2D || texture is Cubemap ? texture : null;
        }

        public static int GetFaceCount(Texture texture)
        {
            return texture is Cubemap ? CubeFaceCount : 1;
        }

        public static TextureFormat GetFormat(Texture texture)
        {
            return texture is Cubemap cubemap ? cubemap.format : AsTexture2D(texture).format;
        }

        /// <summary>1 mip の生データのバイト数（全面の合計）。</summary>
        public static long GetRawMipLength(Texture texture, int mipLevel)
        {
            if (!(texture is Cubemap cubemap))
            {
                return AsTexture2D(texture).GetPixelData<byte>(mipLevel).Length;
            }

            long total = 0;
            foreach (CubemapFace face in CubeFaces)
            {
                total += cubemap.GetPixelData<byte>(mipLevel, face).Length;
            }

            return total;
        }

        /// <summary>1 mip の生データ。Cube は 6 面を面の順に連結する（どの面も同じ長さ）。</summary>
        public static byte[] ReadRawMip(Texture texture, int mipLevel)
        {
            if (!(texture is Cubemap cubemap))
            {
                return AsTexture2D(texture).GetPixelData<byte>(mipLevel).ToArray();
            }

            byte[] result = null;
            for (int face = 0; face < CubeFaces.Length; face++)
            {
                NativeArray<byte> data = cubemap.GetPixelData<byte>(mipLevel, CubeFaces[face]);
                result = result ?? new byte[data.Length * CubeFaces.Length];
                NativeArray<byte>.Copy(data, 0, result, face * data.Length, data.Length);
            }

            return result;
        }

        private static Texture2D AsTexture2D(Texture texture)
        {
            return texture as Texture2D ?? throw new ArgumentException("Texture2D or Cubemap is required.", nameof(texture));
        }
    }
}
