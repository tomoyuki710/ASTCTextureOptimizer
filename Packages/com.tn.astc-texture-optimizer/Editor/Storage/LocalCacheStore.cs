using System;
using System.IO;
using System.Text;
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

    /// <summary>
    /// Local キャッシュ（仕様第10.2節）の読み書き。GUID ごとに
    /// <c>Library/ASTCTextureOptimizer/Cache/&lt;GUID 先頭 2 桁&gt;/&lt;GUID&gt;.json</c> へ保存する。
    /// 書き込みは同じフォルダの一時ファイルに書いてから置き換えるため、途中で止まっても既存のファイルは壊れない。
    /// </summary>
    public sealed class LocalCacheStore
    {
        public const string DefaultRelativeRoot = "Library/ASTCTextureOptimizer/Cache";

        private const string FileExtension = ".json";
        private const string TemporaryExtension = ".tmp";
        private const int GuidLength = 32;

        private static readonly Encoding Utf8WithoutBom = new UTF8Encoding(false);

        public LocalCacheStore()
            : this(GetDefaultRootDirectory())
        {
        }

        /// <summary>保存先のルートを指定する（テストで一時フォルダを使うため）。</summary>
        public LocalCacheStore(string rootDirectory)
        {
            if (string.IsNullOrEmpty(rootDirectory))
            {
                throw new ArgumentException("保存先のルートが空です。", nameof(rootDirectory));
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
                loaded = JsonUtility.FromJson<CacheFile>(File.ReadAllText(path, Utf8WithoutBom));
            }
            catch (Exception exception) when (exception is ArgumentException || exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogWarning($"[{nameof(LocalCacheStore)}] キャッシュを読めないため未解析として扱います: {path} ({exception.Message})");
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
                Debug.LogWarning($"[{nameof(LocalCacheStore)}] キャッシュの内容が不正なため未解析として扱います: {path}");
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

            string path = GetFilePath(file.guid);
            Directory.CreateDirectory(Path.GetDirectoryName(path));

            file.schemaVersion = CacheFile.CurrentSchemaVersion;
            string temporaryPath = path + "." + Guid.NewGuid().ToString("N") + TemporaryExtension;
            try
            {
                File.WriteAllText(temporaryPath, JsonUtility.ToJson(file), Utf8WithoutBom);
                ReplaceFile(temporaryPath, path);
            }
            finally
            {
                if (File.Exists(temporaryPath))
                {
                    File.Delete(temporaryPath);
                }
            }
        }

        private static void ReplaceFile(string temporaryPath, string path)
        {
            if (File.Exists(path))
            {
                File.Replace(temporaryPath, path, null);
                return;
            }

            File.Move(temporaryPath, path);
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
                throw new ArgumentException($"GUID の形式が不正です: {guid}", nameof(guid));
            }
        }
    }
}
