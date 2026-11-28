using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    public enum ScopeRejectReason
    {
        None,
        EmptyPath,
        InvalidCharacters,
        BackslashSeparator,
        AbsolutePath,
        RelativeSegment,
        EmptySegment,
        OutsideAssets,
        AssetsRootItself,
        ToolTemporaryFolder,
        UnknownGuid,
        GuidPathMismatch,
        FileNotFound,
        LinkOrReparsePoint,
        FileSystemCheckFailed,
    }

    public readonly struct ScopeCheckResult
    {
        public ScopeCheckResult(ScopeRejectReason reason, string path)
        {
            Reason = reason;
            Path = path;
        }

        public bool IsInScope => Reason == ScopeRejectReason.None;

        public ScopeRejectReason Reason { get; }

        /// <summary>判定に使った AssetDatabase パス（解決できない場合は null または入力値）。</summary>
        public string Path { get; }

        public LocText Describe()
        {
            switch (Reason)
            {
                case ScopeRejectReason.None:
                    return Loc.Text("対象範囲内", "In scope");
                case ScopeRejectReason.EmptyPath:
                    return Loc.Text("パスが空", "The path is empty");
                case ScopeRejectReason.InvalidCharacters:
                    return Loc.Text("パスに不正な文字を含む", "The path contains invalid characters");
                case ScopeRejectReason.BackslashSeparator:
                    return Loc.Text("不正な区切り文字（\\）を含む", "Contains an invalid separator (\\)");
                case ScopeRejectReason.AbsolutePath:
                    return Loc.Text("絶対パスは対象外", "Absolute paths are not applicable");
                case ScopeRejectReason.RelativeSegment:
                    return Loc.Text("相対参照（. / ..）を含む", "Contains a relative reference (. / ..)");
                case ScopeRejectReason.EmptySegment:
                    return Loc.Text("空のパス要素を含む", "Contains an empty path segment");
                case ScopeRejectReason.OutsideAssets:
                    return Loc.Text("Assets/ 外のため対象外（Packages/、Library/ 等）", "Not applicable because it is outside Assets/ (Packages/, Library/, etc.)");
                case ScopeRejectReason.AssetsRootItself:
                    return Loc.Text("Assets フォルダ自体はファイルではない", "The Assets folder itself is not a file");
                case ScopeRejectReason.ToolTemporaryFolder:
                    return Loc.Text("ツールの一時評価フォルダは対象外", "The tool's temporary evaluation folder is not applicable");
                case ScopeRejectReason.UnknownGuid:
                    return Loc.Text("GUID からパスを解決できない", "Cannot resolve the path from the GUID");
                case ScopeRejectReason.GuidPathMismatch:
                    return Loc.Text("GUID とパスの対応が一致しない", "The GUID and the path do not match");
                case ScopeRejectReason.FileNotFound:
                    return Loc.Text("実ファイルが存在しない", "The actual file does not exist");
                case ScopeRejectReason.LinkOrReparsePoint:
                    return Loc.Text("シンボリックリンク/ジャンクション経由のため対象外", "Not applicable because it is reached through a symbolic link or junction");
                case ScopeRejectReason.FileSystemCheckFailed:
                    return Loc.Text("実ファイルの所在を安全に確認できない", "Cannot safely confirm the location of the actual file");
                default:
                    return Reason.ToString();
            }
        }
    }

    /// <summary>
    /// 最適化対象の範囲判定（仕様第2.1節）。対象は現在のプロジェクトの Assets/ 配下の実ファイルのみ。
    /// 検索・解析・比較・適用・復元など全機能はこのクラスを経由して範囲を判定する。
    /// </summary>
    public static class TextureTargetScope
    {
        public const string AssetsRoot = "Assets";
        public const string ToolTemporaryRoot = "Assets/__AstcOptimizerTemp";

        private const string AssetsPrefix = AssetsRoot + "/";
        private const string ToolTemporaryPrefix = ToolTemporaryRoot + "/";

        private static readonly char[] InvalidPathCharacters = BuildInvalidPathCharacters();

        /// <summary>
        /// 文字列としてのパス判定（AssetDatabase・ファイルシステムに触れない）。
        /// AssetDatabase の正規形（'/' 区切り、大文字小文字は Assets/ を厳密一致）のみ許可する。
        /// </summary>
        public static ScopeCheckResult CheckAssetPathSyntax(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
            {
                return new ScopeCheckResult(ScopeRejectReason.EmptyPath, assetPath);
            }

            if (assetPath.IndexOfAny(InvalidPathCharacters) >= 0)
            {
                return new ScopeCheckResult(ScopeRejectReason.InvalidCharacters, assetPath);
            }

            if (assetPath.IndexOf('\\') >= 0)
            {
                return new ScopeCheckResult(ScopeRejectReason.BackslashSeparator, assetPath);
            }

            if (IsAbsolutePath(assetPath))
            {
                return new ScopeCheckResult(ScopeRejectReason.AbsolutePath, assetPath);
            }

            string[] segments = assetPath.Split('/');
            foreach (string segment in segments)
            {
                if (segment.Length == 0)
                {
                    return new ScopeCheckResult(ScopeRejectReason.EmptySegment, assetPath);
                }

                if (segment == "." || segment == "..")
                {
                    return new ScopeCheckResult(ScopeRejectReason.RelativeSegment, assetPath);
                }
            }

            if (assetPath == AssetsRoot)
            {
                return new ScopeCheckResult(ScopeRejectReason.AssetsRootItself, assetPath);
            }

            // ディレクトリ境界を厳密に確認する（AssetsBackup/ 等を許可しない）。
            if (!assetPath.StartsWith(AssetsPrefix, StringComparison.Ordinal))
            {
                return new ScopeCheckResult(ScopeRejectReason.OutsideAssets, assetPath);
            }

            if (IsToolTemporaryPath(assetPath))
            {
                return new ScopeCheckResult(ScopeRejectReason.ToolTemporaryFolder, assetPath);
            }

            return new ScopeCheckResult(ScopeRejectReason.None, assetPath);
        }

        /// <summary>
        /// ツールの一時評価フォルダ配下か（大文字小文字を区別せず判定し、安全側に倒す）。
        /// </summary>
        public static bool IsToolTemporaryPath(string assetPath)
        {
            if (string.IsNullOrEmpty(assetPath))
            {
                return false;
            }

            bool isRoot = string.Equals(assetPath, ToolTemporaryRoot, StringComparison.OrdinalIgnoreCase);
            return isRoot || assetPath.StartsWith(ToolTemporaryPrefix, StringComparison.OrdinalIgnoreCase);
        }

        /// <summary>
        /// GUID から現在のパスを再解決し、構文・GUID の往復・実ファイルの所在を確認する。
        /// 処理開始時、再インポート/適用/復元の直前に毎回呼ぶ。
        /// </summary>
        public static ScopeCheckResult ResolveGuid(string guid)
        {
            if (string.IsNullOrEmpty(guid))
            {
                return new ScopeCheckResult(ScopeRejectReason.UnknownGuid, null);
            }

            string assetPath = AssetDatabase.GUIDToAssetPath(guid);
            if (string.IsNullOrEmpty(assetPath))
            {
                return new ScopeCheckResult(ScopeRejectReason.UnknownGuid, null);
            }

            ScopeCheckResult syntax = CheckAssetPathSyntax(assetPath);
            if (!syntax.IsInScope)
            {
                return syntax;
            }

            if (AssetDatabase.AssetPathToGUID(assetPath) != guid)
            {
                return new ScopeCheckResult(ScopeRejectReason.GuidPathMismatch, assetPath);
            }

            return CheckFileSystem(assetPath);
        }

        /// <summary>
        /// パス指定の判定（構文 + GUID の存在 + 実ファイル）。
        /// </summary>
        public static ScopeCheckResult CheckAssetPath(string assetPath)
        {
            ScopeCheckResult syntax = CheckAssetPathSyntax(assetPath);
            if (!syntax.IsInScope)
            {
                return syntax;
            }

            string guid = AssetDatabase.AssetPathToGUID(assetPath, AssetPathToGUIDOptions.OnlyExistingAssets);
            if (string.IsNullOrEmpty(guid))
            {
                return new ScopeCheckResult(ScopeRejectReason.UnknownGuid, assetPath);
            }

            return ResolveGuid(guid);
        }

        /// <summary>
        /// 実ファイルが存在し、プロジェクトの Assets フォルダから各階層がリンク/ジャンクションを経由しないこと。
        /// </summary>
        public static ScopeCheckResult CheckFileSystem(string assetPath)
        {
            try
            {
                string projectRoot = GetProjectRoot();
                string current = Path.Combine(projectRoot, AssetsRoot);
                if (IsReparsePoint(current))
                {
                    return new ScopeCheckResult(ScopeRejectReason.LinkOrReparsePoint, assetPath);
                }

                string[] segments = assetPath.Split('/');
                for (int i = 1; i < segments.Length; i++)
                {
                    current = Path.Combine(current, segments[i]);
                    bool isLast = i == segments.Length - 1;
                    bool exists = isLast ? File.Exists(current) : Directory.Exists(current);
                    if (!exists)
                    {
                        return new ScopeCheckResult(ScopeRejectReason.FileNotFound, assetPath);
                    }

                    if (IsReparsePoint(current))
                    {
                        return new ScopeCheckResult(ScopeRejectReason.LinkOrReparsePoint, assetPath);
                    }
                }

                string fullPath = Path.GetFullPath(current);
                string assetsFullPath = Path.GetFullPath(Path.Combine(projectRoot, AssetsRoot)) + Path.DirectorySeparatorChar;
                if (!fullPath.StartsWith(assetsFullPath, StringComparison.OrdinalIgnoreCase))
                {
                    return new ScopeCheckResult(ScopeRejectReason.OutsideAssets, assetPath);
                }

                return new ScopeCheckResult(ScopeRejectReason.None, assetPath);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException || exception is ArgumentException || exception is NotSupportedException)
            {
                return new ScopeCheckResult(ScopeRejectReason.FileSystemCheckFailed, assetPath);
            }
        }

        /// <summary>
        /// Assets 全体の Texture2D を検索する。検索ルートは Assets に限定し、結果の GUID ごとにも範囲を確認する。
        /// </summary>
        public static List<string> FindTextureGuidsInAssets()
        {
            return FindTextureGuids(new[] { AssetsRoot });
        }

        /// <summary>
        /// 指定フォルダ配下の Texture2D を検索する。範囲外のフォルダは無視し、
        /// 有効なフォルダが無ければ 0 件を返す（Assets 全体への暗黙の切替はしない）。
        /// </summary>
        public static List<string> FindTextureGuids(IEnumerable<string> searchFolders)
        {
            List<string> validFolders = new List<string>();
            foreach (string folder in searchFolders)
            {
                if (IsValidSearchFolder(folder))
                {
                    validFolders.Add(folder);
                }
            }

            List<string> result = new List<string>();
            if (validFolders.Count == 0)
            {
                return result;
            }

            HashSet<string> seen = new HashSet<string>();

            // "t:Texture2D" は、Texture2D を中に持つ素材（フォント、TextMesh Pro のフォント、地形、スクリプトで作った .asset）も返す。
            // Import 設定（TextureImporter）が無い素材は形式を変えられないので、対象にしない。
            string[] guids = AssetDatabase.FindAssets("t:Texture2D", validFolders.ToArray());
            foreach (string guid in guids)
            {
                if (!seen.Add(guid))
                {
                    continue;
                }

                ScopeCheckResult scope = ResolveGuid(guid);
                if (scope.IsInScope && HasTextureImporter(scope.Path))
                {
                    result.Add(guid);
                }
            }

            return result;
        }

        /// <summary>
        /// Import 設定（TextureImporter）を持つ画像ファイルか。素材を読み込まずに、Importer の型だけで調べる。
        /// スクリプトで作った Texture2D の .asset、フォント、DDS（IHVImageFormatImporter）などは false。
        /// </summary>
        public static bool HasTextureImporter(string assetPath)
        {
            return AssetDatabase.GetImporterType(assetPath) == typeof(TextureImporter);
        }

        /// <summary>
        /// 検索ルートとして許可するフォルダか（Assets 自体、または Assets/ 配下の実在フォルダ。一時フォルダは不可）。
        /// </summary>
        public static bool IsValidSearchFolder(string folder)
        {
            if (folder == AssetsRoot)
            {
                return true;
            }

            ScopeCheckResult syntax = CheckAssetPathSyntax(folder);
            if (!syntax.IsInScope)
            {
                return false;
            }

            return AssetDatabase.IsValidFolder(folder);
        }

        private static bool IsAbsolutePath(string path)
        {
            if (path.StartsWith("/", StringComparison.Ordinal))
            {
                return true;
            }

            // "C:"、"C:foo" のようなドライブ指定や "file:" 等のスキームを拒否する。
            if (path.IndexOf(':') >= 0)
            {
                return true;
            }

            return Path.IsPathRooted(path);
        }

        private static bool IsReparsePoint(string fullPath)
        {
            FileAttributes attributes = File.GetAttributes(fullPath);
            return (attributes & FileAttributes.ReparsePoint) != 0;
        }

        private static string GetProjectRoot()
        {
            DirectoryInfo parent = Directory.GetParent(Application.dataPath);
            if (parent == null)
            {
                throw new IOException("Project root could not be resolved.");
            }

            return parent.FullName;
        }

        private static char[] BuildInvalidPathCharacters()
        {
            List<char> characters = new List<char>(Path.GetInvalidPathChars());
            characters.AddRange(new[] { '*', '?', '"', '<', '>', '|' });
            for (char c = (char)0; c < (char)32; c++)
            {
                if (!characters.Contains(c))
                {
                    characters.Add(c);
                }
            }

            return characters.ToArray();
        }
    }
}
