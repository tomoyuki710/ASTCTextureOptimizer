using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 一時評価アセットの作業領域 Assets/__AstcOptimizerTemp/&lt;session-id&gt;/（仕様第10.5節、第2.1節）。
    /// 有効な Assets 内素材のバイトだけを複製し（.meta は複製しない＝新 GUID）、
    /// 所有マーカーで確認できる自セッションのフォルダだけを削除する。
    /// </summary>
    public sealed class TemporaryTextureWorkspace : IDisposable
    {
        /// <summary>'.' 始まりのため AssetDatabase にはインポートされない。</summary>
        public const string OwnerMarkerFileName = ".astc-optimizer-session";

        /// <summary>使い回す作業コピーのパス（拡張子ごとに 1 つ）。</summary>
        private readonly Dictionary<string, string> _reusableCopies = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        private int _copyCount;
        private bool _isDisposed;

        private TemporaryTextureWorkspace(string sessionId, string sessionFolder)
        {
            SessionId = sessionId;
            SessionFolder = sessionFolder;
        }

        public string SessionId { get; }

        /// <summary>セッションフォルダの AssetDatabase パス。</summary>
        public string SessionFolder { get; }

        public static TemporaryTextureWorkspace Create()
        {
            if (!AssetDatabase.IsValidFolder(TextureTargetScope.ToolTemporaryRoot))
            {
                AssetDatabase.CreateFolder(TextureTargetScope.AssetsRoot, Path.GetFileName(TextureTargetScope.ToolTemporaryRoot));
            }

            string sessionId = Guid.NewGuid().ToString("N");
            AssetDatabase.CreateFolder(TextureTargetScope.ToolTemporaryRoot, sessionId);
            string sessionFolder = $"{TextureTargetScope.ToolTemporaryRoot}/{sessionId}";

            File.WriteAllText(Path.Combine(ToFullPath(sessionFolder), OwnerMarkerFileName), sessionId);
            return new TemporaryTextureWorkspace(sessionId, sessionFolder);
        }

        /// <summary>
        /// 元画像ファイルのバイトを作業領域へ複製してインポートする。元アセットと .meta には触れない。
        /// </summary>
        public string CreateWorkingCopy(string sourceGuid)
        {
            ThrowIfDisposed();

            string sourcePath = ResolveSourcePath(sourceGuid);
            _copyCount++;
            string destinationAssetPath = $"{SessionFolder}/w{_copyCount}_{Path.GetFileName(sourcePath)}";

            File.Copy(ToFullPath(sourcePath), ToFullPath(destinationAssetPath), false);
            AssetDatabase.ImportAsset(destinationAssetPath, ImportAssetOptions.ForceSynchronousImport);
            return destinationAssetPath;
        }

        /// <summary>
        /// 使い回す作業コピーに、元画像ファイルのバイトを入れる（解析のジョブで、素材ごとにコピーを作って消すのを避けるため）。
        /// 同じ拡張子の作業コピーがすでにあれば、中身を上書きして isReplaced を true にする。このときインポートは呼ばないので、
        /// 呼び出し側が設定を入れてから強制の再インポートを行うこと。無ければ <see cref="CreateWorkingCopy"/> と同じく、
        /// コピーしてインポートする。拡張子ごとに分けるのは、Unity が拡張子で画像の形式を決めるため。
        /// </summary>
        public string AcquireReusableCopy(string sourceGuid, out bool isReplaced)
        {
            ThrowIfDisposed();

            string sourcePath = ResolveSourcePath(sourceGuid);
            string extension = Path.GetExtension(sourcePath);
            isReplaced = _reusableCopies.TryGetValue(extension, out string destinationAssetPath);
            if (!isReplaced)
            {
                _copyCount++;
                destinationAssetPath = $"{SessionFolder}/shared{_copyCount}{extension}";
                _reusableCopies[extension] = destinationAssetPath;
            }

            // 元ファイルが読み取り専用でも次に上書きできるよう、コピーの属性を通常に戻す（File.Copy は属性も写す）。
            string destinationFullPath = ToFullPath(destinationAssetPath);
            File.Copy(ToFullPath(sourcePath), destinationFullPath, true);
            File.SetAttributes(destinationFullPath, FileAttributes.Normal);
            if (!isReplaced)
            {
                AssetDatabase.ImportAsset(destinationAssetPath, ImportAssetOptions.ForceSynchronousImport);
            }

            return destinationAssetPath;
        }

        /// <summary>自セッションの作業パスか（他セッションや元アセットを変更しないための確認）。</summary>
        public bool Owns(string assetPath)
        {
            return assetPath != null && assetPath.StartsWith(SessionFolder + "/", StringComparison.Ordinal);
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            DeleteSessionFolder();
        }

        private void DeleteSessionFolder()
        {
            string markerPath = Path.Combine(ToFullPath(SessionFolder), OwnerMarkerFileName);
            bool isOwned = File.Exists(markerPath) && File.ReadAllText(markerPath) == SessionId;
            if (!isOwned)
            {
                Debug.LogWarning(Loc.T(
                    $"[{nameof(TemporaryTextureWorkspace)}] 所有マーカーを確認できないため削除しません: {SessionFolder}",
                    $"[{nameof(TemporaryTextureWorkspace)}] Not deleted because the ownership marker cannot be confirmed: {SessionFolder}"));
                return;
            }

            AssetDatabase.DeleteAsset(SessionFolder);
            DeleteRootIfEmpty();
        }

        /// <summary>
        /// 古いセッションの清掃（起動時・domain reload 後に呼ぶ。仕様第10.5節）。その時点では作業領域の C# オブジェクトが
        /// すべて失われているので、残っているセッションは使われていない。所有マーカーがあり、内容がフォルダ名と一致する
        /// フォルダだけを削除し、マーカーの無いフォルダやファイルは削除しない。戻り値は削除したフォルダ数。
        /// </summary>
        public static int CleanupStaleSessions()
        {
            string rootFullPath = ToFullPath(TextureTargetScope.ToolTemporaryRoot);
            if (!Directory.Exists(rootFullPath))
            {
                return 0;
            }

            int deletedCount = 0;
            foreach (string directory in Directory.GetDirectories(rootFullPath))
            {
                string sessionId = Path.GetFileName(directory);
                string markerPath = Path.Combine(directory, OwnerMarkerFileName);
                bool isOwned = File.Exists(markerPath) && File.ReadAllText(markerPath) == sessionId;
                if (isOwned && AssetDatabase.DeleteAsset($"{TextureTargetScope.ToolTemporaryRoot}/{sessionId}"))
                {
                    deletedCount++;
                }
            }

            DeleteRootIfEmpty();
            return deletedCount;
        }

        private static void DeleteRootIfEmpty()
        {
            string rootFullPath = ToFullPath(TextureTargetScope.ToolTemporaryRoot);
            bool isRootEmpty = Directory.Exists(rootFullPath) && Directory.GetFileSystemEntries(rootFullPath).Length == 0;
            if (isRootEmpty)
            {
                AssetDatabase.DeleteAsset(TextureTargetScope.ToolTemporaryRoot);
            }
        }

        private static string ResolveSourcePath(string sourceGuid)
        {
            ScopeCheckResult scope = TextureTargetScope.ResolveGuid(sourceGuid);
            if (!scope.IsInScope)
            {
                throw new InvalidOperationException(Loc.T(
                    $"対象範囲外のアセットは複製できません: {scope.Path} ({scope.Describe()})",
                    $"Cannot copy an asset that is out of scope: {scope.Path} ({scope.Describe()})"));
            }

            return scope.Path;
        }

        private void ThrowIfDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(TemporaryTextureWorkspace));
            }
        }

        private static string ToFullPath(string assetPath)
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return Path.Combine(projectRoot, assetPath.Replace('/', Path.DirectorySeparatorChar));
        }
    }
}
