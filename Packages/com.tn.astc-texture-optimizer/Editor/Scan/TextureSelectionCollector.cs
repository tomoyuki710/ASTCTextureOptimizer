using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>選択から集めた解析対象。</summary>
    public sealed class CollectedTargets
    {
        public List<string> Guids = new List<string>();

        /// <summary>範囲外・Texture2D 以外などで除外した選択項目（パスと理由）。</summary>
        public List<string> Excluded = new List<string>();
    }

    /// <summary>
    /// Project ウィンドウの選択（ファイル/フォルダ）を解析対象に正規化する（仕様第2.1節）。
    /// 範囲外（Packages/ 等）の選択は無視し、Packages 等のみを選択した場合は 0 件とする（Assets 全体へは切り替えない）。
    /// 範囲外の素材はロード・ハッシュ計算しない（AssetDatabase のパス確認のみ）。
    /// </summary>
    public static class TextureSelectionCollector
    {
        public static CollectedTargets FromSelection(IEnumerable<string> selectedGuids)
        {
            CollectedTargets result = new CollectedTargets();
            HashSet<string> seen = new HashSet<string>();
            foreach (string guid in selectedGuids)
            {
                string path = AssetDatabase.GUIDToAssetPath(guid);
                if (AssetDatabase.IsValidFolder(path))
                {
                    CollectFolder(path, result, seen);
                    continue;
                }

                ScopeCheckResult scope = TextureTargetScope.ResolveGuid(guid);
                if (!scope.IsInScope)
                {
                    result.Excluded.Add($"{path}: {scope.Describe()}");
                    continue;
                }

                Type mainType = AssetDatabase.GetMainAssetTypeAtPath(scope.Path);
                if (mainType != typeof(Texture2D) && mainType != typeof(Cubemap))
                {
                    result.Excluded.Add(Loc.T($"{path}: Texture2D でも Cubemap でもない", $"{path}: neither a Texture2D nor a Cubemap"));
                    continue;
                }

                if (!TextureTargetScope.HasTextureImporter(scope.Path))
                {
                    result.Excluded.Add(Loc.T(
                        $"{path}: Import 設定を持つ画像ファイルではない（スクリプトで作った Texture2D など）",
                        $"{path}: not an image file with Import settings (such as a Texture2D created by a script)"));
                    continue;
                }

                if (seen.Add(guid))
                {
                    result.Guids.Add(guid);
                }
            }

            result.Guids = result.Guids.OrderBy(AssetDatabase.GUIDToAssetPath, StringComparer.Ordinal).ToList();
            return result;
        }

        private static void CollectFolder(string folder, CollectedTargets result, HashSet<string> seen)
        {
            if (!TextureTargetScope.IsValidSearchFolder(folder))
            {
                result.Excluded.Add(Loc.T($"{folder}: Assets/ 外のフォルダは対象外", $"{folder}: folders outside Assets/ are not applicable"));
                return;
            }

            foreach (string guid in TextureTargetScope.FindTextureGuids(new[] { folder }))
            {
                if (seen.Add(guid))
                {
                    result.Guids.Add(guid);
                }
            }
        }
    }
}
