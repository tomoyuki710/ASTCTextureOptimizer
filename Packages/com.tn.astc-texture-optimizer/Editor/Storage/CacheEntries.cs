using System;
using System.Collections.Generic;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>キャッシュファイル内の検索と更新（入力指紋ごとの source、候補ごとの測定値）。</summary>
    public static class CacheEntries
    {
        /// <summary>1 GUID あたりに残す入力指紋の数。元画像や設定を戻したときに再利用できるよう、直近のものを残す。</summary>
        public const int MaxSources = 3;

        private const double CutoffTolerance = 1e-9;

        public static CacheFile CreateFile(string guid)
        {
            return new CacheFile { guid = guid };
        }

        public static CacheSource FindSource(CacheFile file, string sourceFingerprint)
        {
            return file.sources.Find(source => source.sourceFingerprint == sourceFingerprint);
        }

        /// <summary>指紋の source を先頭（最新）に移して返す。無ければ作る。古いものは <see cref="MaxSources"/> 件まで残す。</summary>
        public static CacheSource GetOrAddSource(CacheFile file, string sourceFingerprint)
        {
            CacheSource source = FindSource(file, sourceFingerprint) ?? new CacheSource { sourceFingerprint = sourceFingerprint };
            file.sources.Remove(source);
            file.sources.Insert(0, source);
            if (file.sources.Count > MaxSources)
            {
                file.sources.RemoveRange(MaxSources, file.sources.Count - MaxSources);
            }

            return source;
        }

        public static CacheCandidate FindCandidate(CacheSource source, CompressionCandidate candidate)
        {
            return source.candidates.Find(entry => IsSameCandidate(entry, candidate));
        }

        /// <summary>同じ format / quality の測定値を置き換える（無ければ追加）。</summary>
        public static void SetCandidate(CacheSource source, CacheCandidate entry)
        {
            int index = source.candidates.FindIndex(existing => existing.format == entry.format && existing.quality == entry.quality);
            if (index >= 0)
            {
                source.candidates[index] = entry;
                return;
            }

            source.candidates.Add(entry);
        }

        /// <summary>アルファ付きの場合、すべての mip に必要な cutoff の指標があるか。Color は cutoff を使わないので常に true。</summary>
        public static bool HasCutoffs(CandidateMetrics metrics, IReadOnlyList<double> requiredCutoffs)
        {
            if (metrics.Usage != TextureUsage.ColorWithAlpha)
            {
                return true;
            }

            foreach (MipAlphaMetrics mip in metrics.AlphaMips)
            {
                foreach (double cutoff in requiredCutoffs)
                {
                    if (!mip.Cutoffs.Exists(c => Math.Abs(c.Cutoff - cutoff) <= CutoffTolerance))
                    {
                        return false;
                    }
                }
            }

            return true;
        }

        private static bool IsSameCandidate(CacheCandidate entry, CompressionCandidate candidate)
        {
            return entry.format == candidate.Format.Name && entry.quality == (int)candidate.Quality;
        }
    }
}
