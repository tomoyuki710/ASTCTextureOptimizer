using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>探索モード（仕様第3章）。Compare は探索ではないためここには含めない。</summary>
    public enum SearchMode
    {
        /// <summary>各ブロックサイズを Best で評価（既定）。</summary>
        Best,
        Normal,
        Fast,

        /// <summary>各ブロックサイズについて Fast/Normal/Best をすべて評価。</summary>
        Exhaustive,
    }

    [Serializable]
    public sealed class SearchSettings
    {
        public SearchMode Mode = SearchMode.Best;

        /// <summary>
        /// 速度優先（Fastest Passing）: 同容量グループ内で Fast → Normal → Best の順に評価し、最初の合格を採用する。
        /// 画質最優先ではない旨を UI に明示すること。
        /// </summary>
        public bool FastestPassing;

        /// <summary>
        /// Compare（仕様第3章）: Mode の全候補を早期終了なしで評価し、合否と指標を記録するだけ（推奨・設定変更はしない）。
        /// 現行が基準未満でも評価する。閾値の校正や目視比較に使う。
        /// </summary>
        public bool CompareAll;
    }

    /// <summary>探索が依存する候補の評価器（実装: 実インポート + 復号 + 指標。テストではモック）。</summary>
    public interface ICandidateEvaluator
    {
        CandidateMetrics Evaluate(CompressionCandidate candidate, long payloadBytes, CancellationToken cancellationToken);
    }

    /// <summary>
    /// 候補探索（仕様第7章）。ペイロードを厳密に計算して同一バイト数でグループ化し、昇順に評価する。
    /// 現行以上のペイロードは評価しない。グループ内は全候補を評価してから最高品質を選ぶ。
    /// 不合格・判定不能・失敗・未評価を区別し、未評価を合格扱いしない。
    /// </summary>
    public static class CandidateSearch
    {
        private static readonly CompressorQuality[] AllQualities = { CompressorQuality.Fast, CompressorQuality.Normal, CompressorQuality.Best };

        public static List<CompressionCandidate> GetCandidates(SearchMode mode)
        {
            List<CompressionCandidate> candidates = new List<CompressionCandidate>();
            foreach (AstcBlockFormat format in AstcBlockFormat.All)
            {
                switch (mode)
                {
                    case SearchMode.Best:
                        candidates.Add(new CompressionCandidate(format, CompressorQuality.Best));
                        break;
                    case SearchMode.Normal:
                        candidates.Add(new CompressionCandidate(format, CompressorQuality.Normal));
                        break;
                    case SearchMode.Fast:
                        candidates.Add(new CompressionCandidate(format, CompressorQuality.Fast));
                        break;
                    default:
                        foreach (CompressorQuality quality in AllQualities)
                        {
                            candidates.Add(new CompressionCandidate(format, quality));
                        }

                        break;
                }
            }

            return candidates;
        }

        /// <summary>
        /// 探索を実行し、result の Status / Recommended / Candidates / Reason / Warnings を設定する。
        /// result.CurrentBytes、Width、Height、MipCount、BaselineMetrics は呼び出し側で設定済みであること。
        /// </summary>
        public static void Search(
            OptimizationResult result,
            ICandidateEvaluator evaluator,
            IQualityPolicy policy,
            QualityProfile profile,
            SearchSettings settings,
            CancellationToken cancellationToken)
        {
            foreach (CandidateRecord _ in SearchSteps(result, evaluator, policy, profile, settings, cancellationToken))
            {
            }
        }

        /// <summary>
        /// ステップ実行用の探索。候補を 1 つ評価するたびにその記録を返す（解析ジョブが候補ごとに Editor へ制御を返すため）。
        /// 最後まで列挙すると <see cref="Search"/> と同じ結果になる。途中で列挙をやめた場合、result は未確定のまま。
        /// </summary>
        public static IEnumerable<CandidateRecord> SearchSteps(
            OptimizationResult result,
            ICandidateEvaluator evaluator,
            IQualityPolicy policy,
            QualityProfile profile,
            SearchSettings settings,
            CancellationToken cancellationToken)
        {
            if (settings.CompareAll)
            {
                foreach (CandidateRecord record in CompareAllSteps(result, evaluator, policy, profile, settings, cancellationToken))
                {
                    yield return record;
                }

                yield break;
            }

            CandidateMetrics baseline = result.BaselineMetrics;
            PolicyVerdict baselineVerdict = policy.CheckBaseline(baseline, profile);
            if (baselineVerdict.Outcome == PolicyOutcome.Undeterminable)
            {
                result.Status = OptimizationStatus.ReviewRequired;
                result.Reason = "現行の画質を判定できない: " + string.Join(" / ", baselineVerdict.Reasons);
                yield break;
            }

            if (baselineVerdict.Outcome == PolicyOutcome.Fail)
            {
                // 仕様第6.1節: 現行が絶対閾値に達していない場合は警告し、現行設定を維持する。
                result.Status = OptimizationStatus.KeepCurrent;
                result.Reason = "現行が絶対閾値を満たしていないため現行設定を維持";
                result.Warnings.AddRange(baselineVerdict.Reasons);
                yield break;
            }

            List<IGrouping<long, CompressionCandidate>> groups = GetCandidates(settings.Mode)
                .GroupBy(candidate => AstcMemoryEstimator.CalculateTotalBytes(result.Width, result.Height, result.MipCount, candidate.Format))
                .OrderBy(group => group.Key)
                .ToList();

            bool isFound = false;
            bool hasSmallerGroup = false;
            bool hasUndeterminable = false;
            bool hasMissing = false;
            foreach (IGrouping<long, CompressionCandidate> group in groups)
            {
                long bytes = group.Key;
                if (isFound)
                {
                    AddNotEvaluated(result, group, bytes, "より小さい容量で合格候補あり");
                    continue;
                }

                if (bytes >= result.CurrentBytes)
                {
                    AddNotEvaluated(result, group, bytes, "現行以上の容量（v1 の推奨対象外）");
                    continue;
                }

                hasSmallerGroup = true;
                List<CompressionCandidate> ordered = OrderWithinGroup(group, settings);
                List<CandidateRecord> passing = new List<CandidateRecord>();
                foreach (CompressionCandidate candidate in ordered)
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        MarkCancelled(result, groups, candidate);
                        yield break;
                    }

                    if (settings.FastestPassing && passing.Count > 0)
                    {
                        AddNotEvaluated(result, new[] { candidate }, bytes, "Fastest Passing: 同容量で先に合格した候補あり");
                        continue;
                    }

                    CandidateRecord record = EvaluateCandidate(evaluator, policy, profile, baseline, candidate, bytes, cancellationToken);
                    result.Candidates.Add(record);
                    yield return record;
                    if (record.Outcome == CandidateOutcome.Passed)
                    {
                        passing.Add(record);
                    }
                    else if (record.Outcome == CandidateOutcome.Undeterminable)
                    {
                        hasUndeterminable = true;
                    }
                    else if (record.Outcome == CandidateOutcome.NotEvaluated)
                    {
                        hasMissing = true;
                    }
                }

                if (passing.Count == 0)
                {
                    continue;
                }

                CandidateRecord selected = settings.FastestPassing ? passing[0] : SelectHighestQuality(passing, policy);
                isFound = true;
                result.Status = OptimizationStatus.Recommend;
                result.Recommended = selected.Candidate;
                result.RecommendedBytes = selected.PayloadBytes;
                result.Reason = settings.FastestPassing
                    ? "合格した最小容量の候補（Fastest Passing: 速度優先）"
                    : $"評価した候補（{settings.Mode} モード）のうち、画質基準を満たす最小容量の候補";
                foreach (string warning in selected.Metrics != null ? policy.Evaluate(selected.Metrics, baseline, profile).Warnings : new List<string>())
                {
                    AddWarning(result, warning);
                }

                if (hasUndeterminable)
                {
                    AddWarning(result, "より小さい容量に判定不能の候補がある（要確認）");
                }

                if (hasMissing)
                {
                    AddWarning(result, "より小さい容量に未評価の候補がある（Analyze で評価すると推奨が小さくなる可能性がある）");
                }
            }

            if (isFound)
            {
                yield break;
            }

            if (hasMissing)
            {
                // 未評価の候補が合格する可能性があるため、現行維持とは判断しない。
                result.Status = OptimizationStatus.NotAnalyzed;
                result.Reason = "合格候補がなく、測定値の無い（未評価の）候補がある。Analyze で不足分を評価する必要がある";
                yield break;
            }

            if (hasUndeterminable)
            {
                result.Status = OptimizationStatus.ReviewRequired;
                result.Reason = "合格候補がなく、判定不能の候補がある";
                yield break;
            }

            result.Status = OptimizationStatus.KeepCurrent;
            result.Reason = hasSmallerGroup ? "現行より小さい候補はすべて画質基準を満たさない" : "現行より小さい候補がない";
        }

        /// <summary>
        /// Compare: 全候補を容量の昇順に評価して記録する。推奨はせず、現行より小さい合格候補のうち最小容量・最高品質のものを
        /// 参考として ReferenceRecommendation に入れる。現行が基準未満でも評価し、その旨を警告に残す。
        /// </summary>
        private static IEnumerable<CandidateRecord> CompareAllSteps(
            OptimizationResult result,
            ICandidateEvaluator evaluator,
            IQualityPolicy policy,
            QualityProfile profile,
            SearchSettings settings,
            CancellationToken cancellationToken)
        {
            CandidateMetrics baseline = result.BaselineMetrics;
            PolicyVerdict baselineVerdict = policy.CheckBaseline(baseline, profile);
            if (baselineVerdict.Outcome != PolicyOutcome.Pass)
            {
                AddWarning(result, "現行が絶対閾値を満たしていない（Compare のため候補は評価する）");
                foreach (string reason in baselineVerdict.Reasons)
                {
                    AddWarning(result, reason);
                }
            }

            List<IGrouping<long, CompressionCandidate>> groups = GetCandidates(settings.Mode)
                .GroupBy(candidate => AstcMemoryEstimator.CalculateTotalBytes(result.Width, result.Height, result.MipCount, candidate.Format))
                .OrderBy(group => group.Key)
                .ToList();

            CandidateRecord reference = null;
            foreach (IGrouping<long, CompressionCandidate> group in groups)
            {
                List<CandidateRecord> passing = new List<CandidateRecord>();
                foreach (CompressionCandidate candidate in OrderWithinGroup(group, new SearchSettings()))
                {
                    if (cancellationToken.IsCancellationRequested)
                    {
                        MarkCancelled(result, groups, candidate);
                        yield break;
                    }

                    CandidateRecord record = EvaluateCandidate(evaluator, policy, profile, baseline, candidate, group.Key, cancellationToken);
                    result.Candidates.Add(record);
                    yield return record;
                    if (record.Outcome == CandidateOutcome.Passed)
                    {
                        passing.Add(record);
                    }
                }

                bool isSmallerThanCurrent = group.Key < result.CurrentBytes;
                if (reference == null && isSmallerThanCurrent && passing.Count > 0)
                {
                    reference = SelectHighestQuality(passing, policy);
                }
            }

            result.Status = OptimizationStatus.Compared;
            result.Recommended = null;
            result.ReferenceRecommendation = reference?.Candidate;
            result.Reason = reference != null
                ? $"Compare: {result.Candidates.Count} 候補を評価（参考: 現行より小さい合格候補の最小は {reference.Candidate.Name}。推奨・設定変更はしない）"
                : $"Compare: {result.Candidates.Count} 候補を評価（現行より小さい合格候補なし。推奨・設定変更はしない）";
        }

        private static List<CompressionCandidate> OrderWithinGroup(IEnumerable<CompressionCandidate> group, SearchSettings settings)
        {
            // 固定順（ブロックサイズ昇順 → Quality）。Fastest Passing は Fast から評価する。
            IOrderedEnumerable<CompressionCandidate> ordered = group.OrderBy(candidate => candidate.Format.BlockWidth);
            return settings.FastestPassing
                ? ordered.ThenBy(candidate => (int)candidate.Quality).ToList()
                : ordered.ThenByDescending(candidate => (int)candidate.Quality).ToList();
        }

        private static CandidateRecord EvaluateCandidate(
            ICandidateEvaluator evaluator,
            IQualityPolicy policy,
            QualityProfile profile,
            CandidateMetrics baseline,
            CompressionCandidate candidate,
            long bytes,
            CancellationToken cancellationToken)
        {
            CandidateRecord record = new CandidateRecord { Candidate = candidate, PayloadBytes = bytes };
            CandidateMetrics metrics;
            try
            {
                metrics = evaluator.Evaluate(candidate, bytes, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (SourceChangedException)
            {
                // 候補の失敗ではなく、テクスチャ全体を未解析にする（古い指紋で保存しない）。
                throw;
            }
            catch (Exception exception)
            {
                metrics = CandidateMetrics.CreateFailed(candidate, bytes, baseline.Usage, exception.GetType().Name + ": " + exception.Message);
            }

            record.Metrics = metrics;
            if (metrics.Status == CandidateEvaluationStatus.Failed)
            {
                record.Outcome = CandidateOutcome.Failed;
                record.Reasons.Add(metrics.FailureReason);
                return record;
            }

            if (metrics.Status == CandidateEvaluationStatus.Missing)
            {
                // 再判定で測定値が無い候補。未評価として記録し、合格扱いしない。
                record.Outcome = CandidateOutcome.NotEvaluated;
                record.Reasons.Add(metrics.FailureReason);
                return record;
            }

            PolicyVerdict verdict = policy.Evaluate(metrics, baseline, profile);
            record.Reasons.AddRange(verdict.Reasons);
            switch (verdict.Outcome)
            {
                case PolicyOutcome.Pass:
                    record.Outcome = CandidateOutcome.Passed;
                    break;
                case PolicyOutcome.Fail:
                    record.Outcome = CandidateOutcome.Rejected;
                    break;
                default:
                    record.Outcome = CandidateOutcome.Undeterminable;
                    break;
            }

            return record;
        }

        /// <summary>順位キー → Quality の高い順 → 固定順（ブロックサイズ昇順）。</summary>
        private static CandidateRecord SelectHighestQuality(List<CandidateRecord> passing, IQualityPolicy policy)
        {
            CandidateRecord best = passing[0];
            double[] bestKey = policy.GetRankKey(best.Metrics);
            for (int i = 1; i < passing.Count; i++)
            {
                double[] key = policy.GetRankKey(passing[i].Metrics);
                int comparison = CompareKeys(key, bestKey);
                if (comparison == 0)
                {
                    comparison = ((int)best.Candidate.Quality).CompareTo((int)passing[i].Candidate.Quality);
                }

                if (comparison == 0)
                {
                    comparison = passing[i].Candidate.Format.BlockWidth.CompareTo(best.Candidate.Format.BlockWidth);
                }

                if (comparison < 0)
                {
                    best = passing[i];
                    bestKey = key;
                }
            }

            return best;
        }

        private static int CompareKeys(double[] a, double[] b)
        {
            for (int i = 0; i < Math.Min(a.Length, b.Length); i++)
            {
                int comparison = a[i].CompareTo(b[i]);
                if (comparison != 0)
                {
                    return comparison;
                }
            }

            return 0;
        }

        private static void MarkCancelled(OptimizationResult result, List<IGrouping<long, CompressionCandidate>> groups, CompressionCandidate firstPending)
        {
            HashSet<CompressionCandidate> recorded = new HashSet<CompressionCandidate>(result.Candidates.Select(record => record.Candidate));
            foreach (IGrouping<long, CompressionCandidate> group in groups)
            {
                foreach (CompressionCandidate candidate in group)
                {
                    if (!recorded.Contains(candidate))
                    {
                        AddNotEvaluated(result, new[] { candidate }, group.Key, "キャンセル");
                    }
                }
            }

            result.Status = OptimizationStatus.Cancelled;
            result.Recommended = null;
            result.Reason = $"キャンセルされた（{firstPending.Name} 以降は未評価）";
        }

        private static void AddNotEvaluated(OptimizationResult result, IEnumerable<CompressionCandidate> candidates, long bytes, string reason)
        {
            foreach (CompressionCandidate candidate in candidates)
            {
                CandidateRecord record = new CandidateRecord
                {
                    Candidate = candidate,
                    PayloadBytes = bytes,
                    Outcome = CandidateOutcome.NotEvaluated,
                };
                record.Reasons.Add(reason);
                result.Candidates.Add(record);
            }
        }

        private static void AddWarning(OptimizationResult result, string warning)
        {
            if (!result.Warnings.Contains(warning))
            {
                result.Warnings.Add(warning);
            }
        }
    }
}
