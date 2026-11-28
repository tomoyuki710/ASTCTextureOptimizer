using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// キャッシュ付きの候補評価器（仕様第10.1・10.3節）。同じ入力指紋で保存済みの測定値があれば返し、
    /// なければ内側の評価器で評価して、成功した候補だけをすぐ保存する（途中で止まっても評価済みの分は残る）。
    /// 内側の評価器は最初に必要になったときに作るので、すべて保存済みならインポートも復号も行わない。
    /// </summary>
    public sealed class CachedCandidateEvaluator : ICandidateEvaluator
    {
        private readonly LocalCacheStore _store;
        private readonly CacheFile _file;
        private readonly CacheSource _source;
        private readonly TextureUsage _usage;
        private readonly IReadOnlyList<double> _requiredCutoffs;
        private readonly Func<ICandidateEvaluator> _createInner;

        private ICandidateEvaluator _inner;

        /// <param name="source">評価対象の入力指紋の source（<paramref name="file"/> に含まれていること）。</param>
        /// <param name="usage">参照画像から判定した用途。保存済みの用途と異なる測定値は使わない。</param>
        /// <param name="requiredCutoffs">測定に必要な cutoff。保存済みの測定値に無ければ評価し直す。</param>
        /// <param name="createInner">実際に評価する評価器を作る関数（最初の不足時に 1 回だけ呼ぶ）。</param>
        public CachedCandidateEvaluator(
            LocalCacheStore store,
            CacheFile file,
            CacheSource source,
            TextureUsage usage,
            IReadOnlyList<double> requiredCutoffs,
            Func<ICandidateEvaluator> createInner)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
            _file = file ?? throw new ArgumentNullException(nameof(file));
            _source = source ?? throw new ArgumentNullException(nameof(source));
            _requiredCutoffs = requiredCutoffs ?? Array.Empty<double>();
            _createInner = createInner ?? throw new ArgumentNullException(nameof(createInner));
            _usage = usage;
            if (!file.sources.Contains(source))
            {
                throw new ArgumentException(Loc.T("source が file に含まれていない。", "source is not contained in file."), nameof(source));
            }
        }

        /// <summary>保存済みの測定値を返した回数。</summary>
        public int CacheHitCount { get; private set; }

        /// <summary>内側の評価器で評価した回数。</summary>
        public int EvaluatedCount { get; private set; }

        /// <summary>内側の評価器を作ったか（false ならインポート・復号は 0 回）。</summary>
        public bool HasCreatedInner => _inner != null;

        public CandidateMetrics Evaluate(CompressionCandidate candidate, long payloadBytes, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (TryGetCached(candidate, payloadBytes, out CandidateMetrics cached))
            {
                CacheHitCount++;
                return cached;
            }

            if (_inner == null)
            {
                _inner = _createInner();
            }

            EvaluatedCount++;
            CandidateMetrics metrics = _inner.Evaluate(candidate, payloadBytes, cancellationToken);
            if (metrics.Status == CandidateEvaluationStatus.Evaluated)
            {
                Store(metrics);
            }

            return metrics;
        }

        /// <summary>保存済みの測定値が使えるか（形式・用途・ペイロード・cutoff が一致すること）。</summary>
        public bool TryGetCached(CompressionCandidate candidate, long payloadBytes, out CandidateMetrics metrics)
        {
            metrics = null;
            CacheCandidate entry = CacheEntries.FindCandidate(_source, candidate);
            if (entry == null || entry.payloadBytes != payloadBytes)
            {
                return false;
            }

            if (!CacheConverter.TryFromCache(entry, out CandidateMetrics restored) || restored.Usage != _usage)
            {
                return false;
            }

            if (!CacheEntries.HasCutoffs(restored, _requiredCutoffs))
            {
                return false;
            }

            metrics = restored;
            return true;
        }

        private void Store(CandidateMetrics metrics)
        {
            CacheEntries.SetCandidate(_source, CacheConverter.ToCache(metrics));
            try
            {
                _store.Save(_file);
            }
            catch (Exception exception) when (exception is IOException || exception is UnauthorizedAccessException)
            {
                // キャッシュは高速化のためのもの。保存できなくても評価結果はそのまま使う。
                Debug.LogWarning(Loc.T(
                    $"[{nameof(CachedCandidateEvaluator)}] キャッシュを保存できませんでした: {_file.guid} ({exception.Message})",
                    $"[{nameof(CachedCandidateEvaluator)}] Could not save the cache: {_file.guid} ({exception.Message})"));
            }
        }
    }
}
