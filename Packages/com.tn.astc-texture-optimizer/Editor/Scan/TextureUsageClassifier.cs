using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    public readonly struct UsageClassification
    {
        public UsageClassification(TextureUsage usage, LocText reason)
        {
            Usage = usage;
            Reason = reason;
        }

        public TextureUsage Usage { get; }

        /// <summary>対象外の理由（対象なら null）。</summary>
        public LocText Reason { get; }

        public bool IsApplicable => Usage != TextureUsage.NotApplicable;
    }

    /// <summary>
    /// テクスチャの用途の推定（仕様第2章）。TextureImporter の設定と、参照インポート結果のアルファで判定する。
    /// マテリアルの参照プロパティによる推定と alpha cutoff の取得は行わない（2026-11-28 のユーザー判断）。
    /// </summary>
    public static class TextureUsageClassifier
    {
        /// <summary>
        /// 法線マップを評価するか（仕様第13章 Phase 5: 評価器を確かめて合格した用途だけ解禁する）。
        /// 目で見て確かめた結果、判定が当てにならなければ false に戻す（そのときは対象外として理由を出す）。
        /// </summary>
        public static readonly bool IsNormalMapEnabled = true;

        /// <summary>データ用テクスチャ（sRGB オフ）を評価するか。考え方は <see cref="IsNormalMapEnabled"/> と同じ。</summary>
        public static readonly bool IsLinearDataEnabled = true;

        private static readonly HashSet<string> HdrExtensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { ".exr", ".hdr" };

        /// <summary>インポート前に Importer 設定だけで判定できる対象外を除外する。</summary>
        public static UsageClassification ClassifyBySettings(AndroidImportSnapshot snapshot)
        {
            bool isCube = snapshot.TextureShape == TextureImporterShape.TextureCube;
            if (!isCube && snapshot.TextureShape != TextureImporterShape.Texture2D)
            {
                return NotApplicable(Loc.Text(
                    $"Texture Shape が {snapshot.TextureShape} のテクスチャは、このツールでは扱わない（2D と Cube だけを扱う）",
                    $"Textures whose Texture Shape is {snapshot.TextureShape} are not handled by this tool (only 2D and Cube are handled)"));
            }

            if (isCube && snapshot.TextureType != TextureImporterType.Default)
            {
                return NotApplicable(Loc.Text(
                    $"Texture Shape が Cube で Texture Type が {snapshot.TextureType} のテクスチャは、このツールでは扱わない（Cube は Default だけを扱う）",
                    $"Cube textures whose Texture Type is {snapshot.TextureType} are not handled by this tool (only Default is handled for Cube)"));
            }

            if (IsHdrSource(snapshot.AssetPath))
            {
                return ClassifyHdr(snapshot);
            }

            switch (snapshot.TextureType)
            {
                case TextureImporterType.Default:
                    break;
                case TextureImporterType.NormalMap:
                    return IsNormalMapEnabled
                        ? new UsageClassification(TextureUsage.NormalMap, null)
                        : NotApplicable(Loc.Text("法線マップは、評価の確認が済んでいないため対象外", "Normal maps are not applicable because their evaluation has not been verified yet"));
                case TextureImporterType.Sprite:
                    return NotApplicable(Loc.Text("Texture Type が Sprite のテクスチャは、このツールでは扱わない", "Textures whose Texture Type is Sprite are not handled by this tool"));
                default:
                    return NotApplicable(Loc.Text(
                        $"Texture Type が {snapshot.TextureType} のテクスチャは、このツールでは扱わない",
                        $"Textures whose Texture Type is {snapshot.TextureType} are not handled by this tool"));
            }

            if (!snapshot.IsSrgb)
            {
                return IsLinearDataEnabled
                    ? new UsageClassification(TextureUsage.LinearData, null)
                    : NotApplicable(Loc.Text("データ用テクスチャ（sRGB オフ）は、評価の確認が済んでいないため対象外", "Data textures (sRGB off) are not applicable because their evaluation has not been verified yet"));
            }

            return new UsageClassification(TextureUsage.Color, null);
        }

        /// <summary>元ファイルが HDR 画像（.exr / .hdr）か。</summary>
        public static bool IsHdrSource(string assetPath)
        {
            return HdrExtensions.Contains(Path.GetExtension(assetPath));
        }

        private static UsageClassification ClassifyHdr(AndroidImportSnapshot snapshot)
        {
            if (snapshot.TextureType != TextureImporterType.Default)
            {
                return NotApplicable(Loc.Text(
                    $"HDR 画像（EXR/HDR）で Texture Type が {snapshot.TextureType} のテクスチャは、このツールでは扱わない",
                    $"HDR images (EXR/HDR) whose Texture Type is {snapshot.TextureType} are not handled by this tool"));
            }

            if (PlayerSettings.colorSpace != ColorSpace.Linear)
            {
                return NotApplicable(Loc.Text(
                    "色空間が Gamma のプロジェクトの HDR 画像（EXR/HDR）は、評価の確認が済んでいないため対象外",
                    "HDR images (EXR/HDR) in a project whose color space is Gamma are not applicable because their evaluation has not been verified yet"));
            }

            if (!snapshot.IsSrgb)
            {
                return NotApplicable(Loc.Text(
                    "sRGB オフの HDR 画像（EXR/HDR）は、評価の確認が済んでいないため対象外",
                    "HDR images (EXR/HDR) with sRGB off are not applicable because their evaluation has not been verified yet"));
            }

            return new UsageClassification(TextureUsage.HdrColor, null);
        }

        /// <summary>
        /// 参照（非圧縮インポート結果）を見て用途を確定する。設定による用途が Color のときだけアルファの有無で分ける
        /// （法線マップは X が A に入り、データ用テクスチャの A はデータなので、アルファ付きの色としては扱わない）。
        /// </summary>
        public static TextureUsage ClassifyReference(TextureUsage settingsUsage, IReadOnlyList<DecodedMip> referenceMips)
        {
            return settingsUsage == TextureUsage.Color ? ClassifyAlpha(referenceMips) : settingsUsage;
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

        private static UsageClassification NotApplicable(LocText reason)
        {
            return new UsageClassification(TextureUsage.NotApplicable, reason);
        }
    }
}
