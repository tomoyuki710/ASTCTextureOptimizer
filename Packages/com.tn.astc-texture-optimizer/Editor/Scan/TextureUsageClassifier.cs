using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;

namespace AstcTextureOptimizer.Editor
{
    public readonly struct UsageClassification
    {
        public UsageClassification(TextureUsage usage, string reason)
        {
            Usage = usage;
            Reason = reason;
        }

        public TextureUsage Usage { get; }

        /// <summary>対象外の理由（対象なら null）。</summary>
        public string Reason { get; }

        public bool IsApplicable => Usage != TextureUsage.NotApplicable;
    }

    /// <summary>
    /// テクスチャの用途の推定（仕様第2章）。現段階は TextureImporter の設定と、参照インポート結果のアルファで判定する。
    /// マテリアルの参照プロパティによる推定と alpha cutoff の取得は Phase 3 で追加する。
    /// </summary>
    public static class TextureUsageClassifier
    {
        private static readonly HashSet<string> HdrExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".exr", ".hdr" };

        /// <summary>インポート前に Importer 設定だけで判定できる対象外を除外する。</summary>
        public static UsageClassification ClassifyBySettings(AndroidImportSnapshot snapshot)
        {
            if (HdrExtensions.Contains(Path.GetExtension(snapshot.AssetPath)))
            {
                return NotApplicable("HDR 画像（EXR/HDR）は v1 の対象外");
            }

            if (snapshot.TextureShape != TextureImporterShape.Texture2D)
            {
                return NotApplicable($"テクスチャ形状 {snapshot.TextureShape} は v1 の対象外");
            }

            switch (snapshot.TextureType)
            {
                case TextureImporterType.Default:
                    break;
                case TextureImporterType.NormalMap:
                    return NotApplicable("Normal Map は法線のデコード規約の確定後に対応（Phase 5）");
                case TextureImporterType.Sprite:
                    return NotApplicable("Sprite は v1 の対象外");
                default:
                    return NotApplicable($"Texture Type {snapshot.TextureType} は v1 の対象外");
            }

            if (!snapshot.IsSrgb)
            {
                return NotApplicable("Linear データ（マスク等、sRGB オフ）は線形データ評価器の検証後に対応（Phase 5）");
            }

            return new UsageClassification(TextureUsage.Color, null);
        }

        /// <summary>
        /// 参照（非圧縮インポート結果）の全 mip のアルファが 255 なら不透明の色、そうでなければアルファ付きの色。
        /// </summary>
        public static TextureUsage ClassifyAlpha(IReadOnlyList<DecodedMip> referenceMips)
        {
            foreach (DecodedMip mip in referenceMips)
            {
                byte[] rgba = mip.Rgba32;
                for (int i = 3; i < rgba.Length; i += 4)
                {
                    if (rgba[i] != 255)
                    {
                        return TextureUsage.ColorWithAlpha;
                    }
                }
            }

            return TextureUsage.Color;
        }

        private static UsageClassification NotApplicable(string reason)
        {
            return new UsageClassification(TextureUsage.NotApplicable, reason);
        }
    }
}
