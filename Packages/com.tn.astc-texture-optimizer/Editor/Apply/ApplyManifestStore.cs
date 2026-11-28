using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 復元の記録（<see cref="ApplyManifest"/>）の保存先。素材ごとに
    /// <c>Library/ASTCTextureOptimizer/Transactions/&lt;GUID&gt;.json</c> へ、一時ファイルに書いてから置き換える。
    /// Library を消すと記録も消え、このツールからは元に戻せなくなる（Git などで戻す）。
    /// </summary>
    public sealed class ApplyManifestStore
    {
        public const string DefaultRelativeRoot = "Library/ASTCTextureOptimizer/Transactions";

        private const string FileExtension = ".json";

        public ApplyManifestStore()
            : this(Path.Combine(Directory.GetParent(Application.dataPath).FullName, DefaultRelativeRoot.Replace('/', Path.DirectorySeparatorChar)))
        {
        }

        /// <summary>保存先を指定する（テストで一時フォルダを使うため）。</summary>
        public ApplyManifestStore(string rootDirectory)
        {
            if (string.IsNullOrEmpty(rootDirectory))
            {
                throw new ArgumentException(Loc.T("保存先が空です。", "The save location is empty."), nameof(rootDirectory));
            }

            RootDirectory = Path.GetFullPath(rootDirectory);
        }

        public string RootDirectory { get; }

        public bool Exists(string guid)
        {
            return LocalCacheStore.IsValidGuid(guid) && File.Exists(GetFilePath(guid));
        }

        /// <summary>記録を読む。無い・壊れている・版が違う場合は false（壊れていれば警告を出す）。</summary>
        public bool TryLoad(string guid, out ApplyManifest manifest)
        {
            manifest = null;
            if (!LocalCacheStore.IsValidGuid(guid))
            {
                return false;
            }

            string path = GetFilePath(guid);
            if (!File.Exists(path))
            {
                return false;
            }

            ApplyManifest loaded;
            try
            {
                loaded = JsonUtility.FromJson<ApplyManifest>(File.ReadAllText(path, AtomicFile.Utf8WithoutBom));
            }
            catch (Exception exception) when (exception is ArgumentException || exception is IOException || exception is UnauthorizedAccessException)
            {
                Debug.LogWarning(Loc.T(
                    $"[{nameof(ApplyManifestStore)}] 復元の記録を読めません: {path} ({exception.Message})",
                    $"[{nameof(ApplyManifestStore)}] Cannot read the revert record: {path} ({exception.Message})"));
                return false;
            }

            bool isValid = loaded != null && loaded.schemaVersion == ApplyManifest.CurrentSchemaVersion && loaded.guid == guid;
            if (!isValid)
            {
                Debug.LogWarning(Loc.T(
                    $"[{nameof(ApplyManifestStore)}] 復元の記録の内容が不正です: {path}",
                    $"[{nameof(ApplyManifestStore)}] The revert record is invalid: {path}"));
                return false;
            }

            manifest = loaded;
            return true;
        }

        public void Save(ApplyManifest manifest)
        {
            if (manifest == null || !LocalCacheStore.IsValidGuid(manifest.guid))
            {
                throw new ArgumentException(Loc.T("復元の記録の GUID が不正です。", "The GUID of the revert record is invalid."), nameof(manifest));
            }

            manifest.schemaVersion = ApplyManifest.CurrentSchemaVersion;
            AtomicFile.WriteAllText(GetFilePath(manifest.guid), JsonUtility.ToJson(manifest, true));
        }

        public void Delete(string guid)
        {
            if (Exists(guid))
            {
                File.Delete(GetFilePath(guid));
            }
        }

        /// <summary>記録のある素材の GUID（「適用したものをすべて元に戻す」用）。</summary>
        public List<string> GetGuids()
        {
            List<string> guids = new List<string>();
            if (!Directory.Exists(RootDirectory))
            {
                return guids;
            }

            foreach (string path in Directory.GetFiles(RootDirectory, "*" + FileExtension))
            {
                string guid = Path.GetFileNameWithoutExtension(path);
                if (LocalCacheStore.IsValidGuid(guid))
                {
                    guids.Add(guid);
                }
            }

            guids.Sort(StringComparer.Ordinal);
            return guids;
        }

        public string GetFilePath(string guid)
        {
            if (!LocalCacheStore.IsValidGuid(guid))
            {
                throw new ArgumentException(Loc.T($"GUID の形式が不正です: {guid}", $"Invalid GUID format: {guid}"), nameof(guid));
            }

            return Path.Combine(RootDirectory, guid + FileExtension);
        }
    }
}
