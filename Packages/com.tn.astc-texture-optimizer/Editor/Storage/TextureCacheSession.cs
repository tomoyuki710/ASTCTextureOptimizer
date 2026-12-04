using System;
using System.Collections.Generic;
using System.IO;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 1 テクスチャの解析中に使うキャッシュ（仕様第10.1〜10.3節）。入力指紋で source を選び、
    /// 現行設定の署名が一致すれば現行の結果（寸法・形式・現行の指標）を復元する。
    /// キャッシュが無い・壊れている・版が違う場合は空の状態から始め、保存時に置き換える。
    /// </summary>
    public sealed class TextureCacheSession
    {
        private TextureCacheSession(LocalCacheStore store, CacheFile file, CacheSource source, CacheLoadStatus loadStatus, string currentSignature, string sourceFileSha256)
        {
            Store = store;
            File = file;
            Source = source;
            LoadStatus = loadStatus;
            CurrentSignature = currentSignature;
            SourceFileSha256 = sourceFileSha256;
        }

        public LocalCacheStore Store { get; }

        public CacheFile File { get; }

        /// <summary>今回の入力指紋の source（無ければ新しく作ったもの）。</summary>
        public CacheSource Source { get; }

        public CacheLoadStatus LoadStatus { get; }

        public string CurrentSignature { get; }

        /// <summary>入力指紋に使った元ファイルの SHA-256（作業コピーとの照合に使う）。</summary>
        public string SourceFileSha256 { get; }

        public static TextureCacheSession Open(LocalCacheStore store, string guid, string assetPath, AndroidEnvironmentReport environment, MetricsParameters parameters)
        {
            TextureImporter importer = AssetImporter.GetAtPath(assetPath) as TextureImporter;
            if (importer == null)
            {
                throw new InvalidOperationException(Loc.T($"TextureImporter を取得できない: {assetPath}", $"Cannot get the TextureImporter: {assetPath}"));
            }

            string fileSha256 = CacheFingerprint.ComputeFileSha256(assetPath);
            string fingerprint = CacheFingerprint.ComputeSourceFingerprint(guid, fileSha256, importer, environment, parameters);
            string currentSignature = CacheFingerprint.ComputeCurrentSignature(importer);
            CacheFile file = store.TryLoad(guid, out CacheFile loaded, out CacheLoadStatus status) ? loaded : CacheEntries.CreateFile(guid);
            CacheSource source = CacheEntries.GetOrAddSource(file, fingerprint);
            return new TextureCacheSession(store, file, source, status, currentSignature, fileSha256);
        }

        /// <summary>
        /// 保存済みの現行の結果を result に復元する。現行設定の署名・形式・用途が一致し、現行の指標に
        /// 必要な cutoff がそろっている場合だけ true（インポート・復号を省略できる）。
        /// </summary>
        public bool TryRestoreCurrent(OptimizationResult result, IReadOnlyList<double> requiredCutoffs)
        {
            bool isSameCurrent = Source.currentSignature == CurrentSignature && Source.isCurrentAstc;
            if (!isSameCurrent || !Source.hasBaseline)
            {
                return false;
            }

            bool isFormatKnown = CacheConverter.TryParseFormat(Source.currentFormat, out AstcBlockFormat format);
            if (!isFormatKnown || !Enum.TryParse(Source.usage, out TextureUsage usage))
            {
                return false;
            }

            if (!CacheConverter.TryFromCache(Source.baseline, out CandidateMetrics baseline) || baseline.Usage != usage)
            {
                return false;
            }

            if (!CacheEntries.HasCutoffs(baseline, requiredCutoffs))
            {
                return false;
            }

            result.Width = Source.width;
            result.Height = Source.height;
            result.MipCount = Source.mipCount;
            result.FaceCount = Math.Max(1, Source.faceCount);
            result.HdrExposures = usage == TextureUsage.HdrColor ? Source.hdrExposures : null;
            result.CurrentFormat = format.Name;
            result.CurrentQuality = Source.currentQuality;
            result.CurrentBytes = AstcMemoryEstimator.CalculateTotalBytes(Source.width, Source.height, Source.mipCount, format, result.FaceCount);
            result.Usage = usage;
            result.BaselineMetrics = baseline;
            return true;
        }

        /// <summary>現行の結果（ASTC であり、現行の指標まで評価できたもの）を保存する。</summary>
        /// <summary>
        /// 今の設定の実効形式が ASTC LDR ではない（評価対象外）と分かったことを保存する。
        /// 入力指紋と現行設定の署名が同じ間は、次回の解析・再判定でインポートせずに対象外と判定できる。
        /// </summary>
        public void StoreNonAstcCurrent(string effectiveFormat)
        {
            Source.currentSignature = CurrentSignature;
            Source.isCurrentAstc = false;
            Source.currentFormat = effectiveFormat;
            Source.hasBaseline = false;
            TrySave();
        }

        /// <summary>保存済みの「今の設定は ASTC LDR ではない」を戻す。入力指紋と現行設定の署名が同じときだけ true。</summary>
        public bool TryRestoreNonAstcCurrent(out string effectiveFormat)
        {
            bool isSameCurrent = Source.currentSignature == CurrentSignature;
            bool isNonAstc = isSameCurrent && !Source.isCurrentAstc && !string.IsNullOrEmpty(Source.currentFormat);
            effectiveFormat = isNonAstc ? Source.currentFormat : null;
            return isNonAstc;
        }

        public void StoreCurrent(OptimizationResult result, bool isSrgb)
        {
            bool isEvaluated = result.BaselineMetrics != null && result.BaselineMetrics.Status == CandidateEvaluationStatus.Evaluated;
            if (!isEvaluated)
            {
                return;
            }

            Source.currentSignature = CurrentSignature;
            Source.isCurrentAstc = true;
            Source.currentFormat = result.CurrentFormat;
            Source.currentQuality = result.CurrentQuality;
            Source.width = result.Width;
            Source.height = result.Height;
            Source.mipCount = result.MipCount;
            Source.faceCount = result.FaceCount;
            Source.hdrExposures = result.HdrExposures;
            Source.isSrgb = isSrgb;
            Source.usage = result.Usage.ToString();
            Source.hasBaseline = true;
            Source.baseline = CacheConverter.ToCache(result.BaselineMetrics);
            TrySave();
        }

        public CachedCandidateEvaluator CreateCandidateEvaluator(TextureUsage usage, IReadOnlyList<double> requiredCutoffs, Func<ICandidateEvaluator> createInner)
        {
            return new CachedCandidateEvaluator(Store, File, Source, usage, requiredCutoffs, createInner);
        }

        private void TrySave()
        {
            try
            {
                Store.Save(File);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // キャッシュは高速化のためのもの。保存できなくても解析結果はそのまま使う。
                Debug.LogWarning(Loc.T(
                    $"[{nameof(TextureCacheSession)}] キャッシュを保存できませんでした: {File.guid} ({exception.Message})",
                    $"[{nameof(TextureCacheSession)}] Could not save the cache: {File.guid} ({exception.Message})"));
            }
        }
    }
}
