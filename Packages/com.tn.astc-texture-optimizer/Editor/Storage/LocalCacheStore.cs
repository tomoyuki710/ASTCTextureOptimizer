using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>キャッシュファイルの読み込み結果。</summary>
    public enum CacheLoadStatus
    {
        /// <summary>読み込めた。</summary>
        Loaded,

        /// <summary>ファイルが無い（未解析）。</summary>
        Missing,

        /// <summary>JSON として読めない、または内容が不正（その GUID だけ未解析扱い）。</summary>
        Corrupted,

        /// <summary>schema version が現在と異なる（未解析扱い）。</summary>
        SchemaMismatch,
    }

    /// <summary>保存済みのキャッシュの件数と合計容量。</summary>
    public readonly struct CacheStatistics
    {
        public CacheStatistics(int fileCount, long totalBytes)
        {
            FileCount = fileCount;
            TotalBytes = totalBytes;
        }

        /// <summary>キャッシュのファイル数（= キャッシュのあるテクスチャの数）。</summary>
        public int FileCount { get; }

        public long TotalBytes { get; }
    }

    /// <summary>
    /// Local キャッシュ（仕様第10.2節）の読み書き。GUID ごとに
    /// <c>Library/ASTCTextureOptimizer/Cache/&lt;GUID 先頭 2 桁&gt;/&lt;GUID&gt;.json</c> へ保存する。
    /// 書き込みは同じフォルダの一時ファイルに書いてから置き換えるため、途中で止まっても既存のファイルは壊れない。
    /// </summary>
    public sealed class LocalCacheStore
    {
        public const string DefaultRelativeRoot = "Library/ASTCTextureOptimizer/Cache";

        private const string FileExtension = ".json";
        private const int GuidLength = 32;


        public LocalCacheStore()
            : this(GetDefaultRootDirectory())
        {
        }

        /// <summary>保存先のルートを指定する（テストで一時フォルダを使うため）。</summary>
        public LocalCacheStore(string rootDirectory)
        {
            if (string.IsNullOrEmpty(rootDirectory))
            {
                throw new ArgumentException(Loc.T("保存先のルートが空です。", "The root of the save location is empty."), nameof(rootDirectory));
            }

            RootDirectory = Path.GetFullPath(rootDirectory);
        }

        public string RootDirectory { get; }

        public static string GetDefaultRootDirectory()
        {
            string projectRoot = Directory.GetParent(Application.dataPath).FullName;
            return Path.Combine(projectRoot, DefaultRelativeRoot.Replace('/', Path.DirectorySeparatorChar));
        }

        public static bool IsValidGuid(string guid)
        {
            if (guid == null || guid.Length != GuidLength)
            {
                return false;
            }

            foreach (char c in guid)
            {
                bool isDigit = c >= '0' && c <= '9';
                bool isLowerHex = c >= 'a' && c <= 'f';
                if (!isDigit && !isLowerHex)
                {
                    return false;
                }
            }

            return true;
        }

        public string GetFilePath(string guid)
        {
            ThrowIfInvalidGuid(guid);
            return Path.Combine(RootDirectory, guid.Substring(0, 2), guid + FileExtension);
        }

        /// <summary>
        /// キャッシュを読み込む。読めた場合だけ true。ファイルが無い・壊れている・schema version が違う場合は
        /// false を返し、<paramref name="status"/> で理由を示す（いずれもその GUID は未解析として扱う）。
        /// </summary>
        public bool TryLoad(string guid, out CacheFile file, out CacheLoadStatus status)
        {
            file = null;
            string path = GetFilePath(guid);
            if (!File.Exists(path))
            {
                status = CacheLoadStatus.Missing;
                return false;
            }

            CacheFile loaded;
            try
            {
                loaded = JsonUtility.FromJson<CacheFile>(File.ReadAllText(path, AtomicFile.Utf8WithoutBom));
            }
            catch (Exception exception) when (exception is ArgumentException || exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogWarning(Loc.T(
                    $"[{nameof(LocalCacheStore)}] キャッシュを読めないため未解析として扱います: {path} ({exception.Message})",
                    $"[{nameof(LocalCacheStore)}] Treated as not analyzed because the cache cannot be read: {path} ({exception.Message})"));
                status = CacheLoadStatus.Corrupted;
                return false;
            }

            if (loaded != null && loaded.schemaVersion != CacheFile.CurrentSchemaVersion)
            {
                status = CacheLoadStatus.SchemaMismatch;
                return false;
            }

            if (!IsWellFormed(loaded, guid))
            {
                Debug.LogWarning(Loc.T(
                    $"[{nameof(LocalCacheStore)}] キャッシュの内容が不正なため未解析として扱います: {path}",
                    $"[{nameof(LocalCacheStore)}] Treated as not analyzed because the cache content is invalid: {path}"));
                status = CacheLoadStatus.Corrupted;
                return false;
            }

            file = loaded;
            status = CacheLoadStatus.Loaded;
            return true;
        }

        /// <summary>キャッシュを保存する。一時ファイルに書いてから置き換える。</summary>
        public void Save(CacheFile file)
        {
            if (file == null)
            {
                throw new ArgumentNullException(nameof(file));
            }

            file.schemaVersion = CacheFile.CurrentSchemaVersion;
            AtomicFile.WriteAllText(GetFilePath(file.guid), JsonUtility.ToJson(file));
        }

        /// <summary>保存済みのキャッシュの件数と合計容量（キャッシュの形をしたファイルだけを数える。書き込み途中の一時ファイルは数えない）。</summary>
        public CacheStatistics GetStatistics()
        {
            int count = 0;
            long bytes = 0;
            foreach (string path in EnumerateCacheFiles())
            {
                count++;
                bytes += new FileInfo(path).Length;
            }

            return new CacheStatistics(count, bytes);
        }

        /// <summary>
        /// キャッシュをすべて削除し、削除した件数を返す。安全のため、キャッシュの形をしたファイル
        /// （<c>&lt;GUID 先頭 2 桁&gt;/&lt;GUID&gt;.json</c> と、同じフォルダの書き込み途中の一時ファイル）だけを消し、
        /// 空になったフォルダを片付ける。それ以外のファイル・フォルダ（ルートの外を含む）には触れない。
        /// </summary>
        public int DeleteAll()
        {
            if (!Directory.Exists(RootDirectory))
            {
                return 0;
            }

            int deleted = 0;
            foreach (string folder in Directory.GetDirectories(RootDirectory))
            {
                if (!IsShardFolderName(Path.GetFileName(folder)))
                {
                    continue;
                }

                foreach (string path in Directory.GetFiles(folder))
                {
                    string name = Path.GetFileName(path);
                    if (IsCacheFileName(name))
                    {
                        File.Delete(path);
                        deleted++;
                    }
                    else if (IsTemporaryFileName(name))
                    {
                        File.Delete(path);
                    }
                }

                DeleteIfEmpty(folder);
            }

            DeleteIfEmpty(RootDirectory);
            return deleted;
        }

        private IEnumerable<string> EnumerateCacheFiles()
        {
            if (!Directory.Exists(RootDirectory))
            {
                yield break;
            }

            foreach (string folder in Directory.GetDirectories(RootDirectory))
            {
                if (!IsShardFolderName(Path.GetFileName(folder)))
                {
                    continue;
                }

                foreach (string path in Directory.GetFiles(folder, "*" + FileExtension))
                {
                    if (IsCacheFileName(Path.GetFileName(path)))
                    {
                        yield return path;
                    }
                }
            }
        }

        /// <summary>GUID 先頭 2 桁のフォルダ名（小文字の 16 進 2 桁）か。</summary>
        private static bool IsShardFolderName(string name)
        {
            return name != null && name.Length == 2 && IsValidGuid(name + new string('0', GuidLength - 2));
        }

        /// <summary>&lt;GUID&gt;.json か。</summary>
        private static bool IsCacheFileName(string name)
        {
            bool hasExtension = name.EndsWith(FileExtension, StringComparison.Ordinal);
            return hasExtension && IsValidGuid(name.Substring(0, name.Length - FileExtension.Length));
        }

        /// <summary>書き込み途中の一時ファイル（<c>&lt;GUID&gt;.json.&lt;id&gt;.tmp</c>。<see cref="AtomicFile"/> が作る）か。</summary>
        private static bool IsTemporaryFileName(string name)
        {
            bool isTemporary = name.EndsWith(".tmp", StringComparison.Ordinal) && name.Length > GuidLength + FileExtension.Length;
            return isTemporary && IsCacheFileName(name.Substring(0, GuidLength + FileExtension.Length));
        }

        private static void DeleteIfEmpty(string folder)
        {
            if (Directory.Exists(folder) && Directory.GetFileSystemEntries(folder).Length == 0)
            {
                Directory.Delete(folder);
            }
        }

        private static bool IsWellFormed(CacheFile file, string guid)
        {
            if (file == null || file.guid != guid || file.sources == null)
            {
                return false;
            }

            foreach (CacheSource source in file.sources)
            {
                bool hasRequiredFields = source != null && !string.IsNullOrEmpty(source.sourceFingerprint);
                if (!hasRequiredFields || source.candidates == null)
                {
                    return false;
                }

                foreach (CacheCandidate candidate in source.candidates)
                {
                    bool hasMips = candidate != null && candidate.colorMips != null;
                    if (!hasMips || candidate.alphaMips == null)
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static void ThrowIfInvalidGuid(string guid)
        {
            if (!IsValidGuid(guid))
            {
                throw new ArgumentException(Loc.T($"GUID の形式が不正です: {guid}", $"Invalid GUID format: {guid}"), nameof(guid));
            }
        }
    }
}
