using System;
using System.Collections.Generic;
using System.Security.Cryptography;
using Unity.Collections;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 一時評価アセットを実際の Android TextureImporter でインポートした結果（仕様第5.2節）。
    /// Texture は次のインポートで内容が置き換わるため、必要なデータは直ちに取り出すこと。
    /// </summary>
    public sealed class ImportedTexture
    {
        public ImportedTexture(
            string label,
            Texture2D texture,
            TextureImporterFormat requestedFormat,
            int requestedQuality,
            long[] mipByteCounts,
            string rawSha256)
        {
            Label = label;
            Texture = texture;
            RequestedFormat = requestedFormat;
            RequestedQuality = requestedQuality;
            Width = texture.width;
            Height = texture.height;
            MipCount = texture.mipmapCount;
            Format = texture.format;
            GraphicsFormat = texture.graphicsFormat;
            IsSrgb = GraphicsFormatUtility.IsSRGBFormat(texture.graphicsFormat);
            MipByteCounts = mipByteCounts;
            RawSha256 = rawSha256;
        }

        public string Label { get; }

        public Texture2D Texture { get; }

        public TextureImporterFormat RequestedFormat { get; }

        public int RequestedQuality { get; }

        public int Width { get; }

        public int Height { get; }

        public int MipCount { get; }

        public TextureFormat Format { get; }

        public GraphicsFormat GraphicsFormat { get; }

        public bool IsSrgb { get; }

        public IReadOnlyList<long> MipByteCounts { get; }

        public long TotalBytes
        {
            get
            {
                long total = 0;
                foreach (long bytes in MipByteCounts)
                {
                    total += bytes;
                }

                return total;
            }
        }

        /// <summary>全 mip の生データ（GetPixelData を mip 順に連結）の SHA-256（小文字 16 進）。</summary>
        public string RawSha256 { get; }
    }

    /// <summary>
    /// Unity の TextureImporter を正解（ground truth）として、参照・現行・候補をインポートする（仕様第5章）。
    /// 元アセットは変更せず、TemporaryTextureWorkspace 内の作業コピーだけを再インポートする。
    /// 各インポートは毎回元画像ファイル（のコピー）から行われ、前候補の圧縮結果は利用しない。
    /// </summary>
    public sealed class UnityImporterBackend
    {
        private readonly TemporaryTextureWorkspace _workspace;
        private readonly AndroidImportSnapshot _source;

        public UnityImporterBackend(TemporaryTextureWorkspace workspace, AndroidImportSnapshot source)
        {
            _workspace = workspace ?? throw new ArgumentNullException(nameof(workspace));
            _source = source ?? throw new ArgumentNullException(nameof(source));
            WorkingAssetPath = _workspace.CreateWorkingCopy(_source.Guid);
        }

        public string WorkingAssetPath { get; }

        /// <summary>非圧縮参照: Android を RGBA32 に明示し、その他の設定は保持する。</summary>
        public ImportedTexture ImportReference()
        {
            TextureImporterPlatformSettings android = _source.CreateAndroidOverrideBase();
            android.format = TextureImporterFormat.RGBA32;
            return Import("Reference(RGBA32)", android, true);
        }

        /// <summary>現行版: 元と同じ Android 設定（override の有無も含めて再現）。</summary>
        public ImportedTexture ImportCurrent()
        {
            TextureImporterPlatformSettings android = _source.HasAndroidOverride ? _source.CopyAndroidPlatformSettings() : null;
            return Import("Current", android, true);
        }

        /// <summary>候補版: 指定 ASTC 形式と Quality の Android override。</summary>
        public ImportedTexture ImportCandidate(CompressionCandidate candidate, bool isReadable = true)
        {
            TextureImporterPlatformSettings android = _source.CreateAndroidOverrideBase();
            android.format = candidate.Format.ImporterFormat;
            android.compressionQuality = (int)candidate.Quality;
            return Import(candidate.Name, android, isReadable);
        }

        /// <summary>
        /// 作業コピーの Importer。設定の等価性検証にのみ使用する。
        /// </summary>
        public TextureImporter GetWorkingImporter()
        {
            return (TextureImporter)AssetImporter.GetAtPath(WorkingAssetPath);
        }

        /// <param name="androidSettings">null の場合は Android override を削除（既定設定を使用）。</param>
        private ImportedTexture Import(string label, TextureImporterPlatformSettings androidSettings, bool isReadable)
        {
            if (!_workspace.Owns(WorkingAssetPath))
            {
                throw new InvalidOperationException(Loc.T($"作業領域外のアセットは再インポートしません: {WorkingAssetPath}", $"Assets outside the workspace are not reimported: {WorkingAssetPath}"));
            }

            TextureImporter importer = GetWorkingImporter();
            if (importer == null)
            {
                throw new InvalidOperationException(Loc.T($"作業コピーの TextureImporter を取得できません: {WorkingAssetPath}", $"Cannot get the TextureImporter of the working copy: {WorkingAssetPath}"));
            }

            ApplySettings(importer, androidSettings, isReadable);
            importer.SaveAndReimport();

            Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(WorkingAssetPath);
            if (texture == null)
            {
                throw new InvalidOperationException(Loc.T($"インポート結果の Texture2D を読み込めません: {WorkingAssetPath}", $"Cannot load the imported Texture2D: {WorkingAssetPath}"));
            }

            TextureImporterFormat requestedFormat = androidSettings != null ? androidSettings.format : _source.EffectiveFormat;
            int requestedQuality = androidSettings != null ? androidSettings.compressionQuality : _source.EffectiveCompressionQuality;

            long[] mipBytes = new long[texture.mipmapCount];
            string sha256 = null;
            if (texture.isReadable)
            {
                sha256 = ComputeRawSha256(texture, mipBytes);
            }

            return new ImportedTexture(label, texture, requestedFormat, requestedQuality, mipBytes, sha256);
        }

        private void ApplySettings(TextureImporter importer, TextureImporterPlatformSettings androidSettings, bool isReadable)
        {
            importer.SetTextureSettings(_source.CopyTextureSettings());
            importer.SetPlatformTextureSettings(_source.CopyDefaultPlatformSettings());

            if (androidSettings != null)
            {
                importer.SetPlatformTextureSettings(androidSettings);
            }
            else
            {
                importer.ClearPlatformTextureSettings(AndroidImportSnapshot.AndroidPlatformName);
            }

            // 一時アセットに限り isReadable を変更できる（元アセットの isReadable は変更しない）。
            importer.isReadable = isReadable;
        }

        private static string ComputeRawSha256(Texture2D texture, long[] mipBytes)
        {
            using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                for (int mip = 0; mip < texture.mipmapCount; mip++)
                {
                    NativeArray<byte> data = texture.GetPixelData<byte>(mip);
                    byte[] bytes = data.ToArray();
                    mipBytes[mip] = bytes.LongLength;
                    hash.AppendData(bytes);
                }

                return ToHex(hash.GetHashAndReset());
            }
        }

        public static string ToHex(byte[] bytes)
        {
            char[] chars = new char[bytes.Length * 2];
            const string digits = "0123456789abcdef";
            for (int i = 0; i < bytes.Length; i++)
            {
                chars[i * 2] = digits[bytes[i] >> 4];
                chars[(i * 2) + 1] = digits[bytes[i] & 0xF];
            }

            return new string(chars);
        }
    }
}
