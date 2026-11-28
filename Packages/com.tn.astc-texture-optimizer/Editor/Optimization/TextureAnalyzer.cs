using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>1 テクスチャの解析条件。</summary>
    public sealed class TextureAnalysisSettings
    {
        public QualityProfile Profile = QualityProfile.CreateStrict();
        public MetricsParameters Parameters = MetricsParameters.CreateDefault();
        public SearchSettings Search = new SearchSettings();

        /// <summary>マテリアルから確実に取得できた alpha cutoff。null/空なら不明（アルファ付きは要確認）。</summary>
        public IReadOnlyList<double> KnownCutoffs;

        /// <summary>進捗の通知先（任意）。同期インポートの前に呼ばれるので、処理中の内容を事前に表示できる。</summary>
        public Action<AnalysisProgressInfo> Progress;

        /// <summary>Local キャッシュ（仕様第10.2節）。null ならキャッシュを使わず、毎回インポートして評価する。</summary>
        public LocalCacheStore Cache;
    }

    /// <summary>解析の進捗（仕様第9.1節の表示項目の一部）。</summary>
    public sealed class AnalysisProgressInfo
    {
        public string AssetPath;
        public string Stage;

        /// <summary>評価中の候補（候補評価の段階のみ）。</summary>
        public string Candidate;
        public int CandidateIndex;

        /// <summary>候補数の上限（早期終了で実際の評価数は少なくなる）。</summary>
        public int CandidateLimit;
    }

    /// <summary>
    /// 1 テクスチャの解析（仕様第7章の擬似コード）: 範囲確認 → 環境確認 → 用途判定 → 現行・参照のインポート →
    /// 現行の評価 → 候補探索。元アセットは変更せず、一時評価アセットだけを再インポートする。
    /// キャッシュが有効なら、保存済みの現行の結果と候補の測定値を使い、不足分だけをインポート・評価する（仕様第10.3節）。
    /// Unity API を使うためメインスレッドで呼ぶこと。
    /// </summary>
    public static class TextureAnalyzer
    {
        public const string StageImportCurrent = "現行版のインポートと復号";
        public const string StagePrepareReference = "非圧縮参照のインポートと現行版の画質評価";
        public const string StageEvaluateCandidate = "候補の圧縮・復号・画質評価";
        public const string StageRejudge = "保存済みの指標による再判定";
        public static OptimizationResult Analyze(string guid, TextureAnalysisSettings settings, CancellationToken cancellationToken)
        {
            using (TextureAnalysisRun run = CreateAnalysisRun(guid, settings, cancellationToken))
            {
                return run.RunToEnd();
            }
        }

        /// <summary>
        /// ステップ実行用の解析（解析ジョブ用）。<see cref="TextureAnalysisRun.Step"/> を呼ぶたびに 1 段階
        /// （現行のインポート、参照の準備と現行の評価、候補 1 つ）だけ進む。途中で Dispose すると作業領域を消して中断する。
        /// </summary>
        public static TextureAnalysisRun CreateAnalysisRun(string guid, TextureAnalysisSettings settings, CancellationToken cancellationToken)
        {
            OptimizationResult result = CreateResult(guid);
            return new TextureAnalysisRun(result, AnalyzeSteps(result, settings, cancellationToken));
        }

        /// <summary>
        /// 再判定（仕様第10.3節）: 保存済みの現行の結果と候補の測定値だけで、現在の閾値・探索条件で判定し直す。
        /// インポート・圧縮・復号は行わない。測定値の無い候補は未評価として扱い、合格にしない。
        /// 現行の結果が保存されていなければ <see cref="OptimizationStatus.NotAnalyzed"/>。settings.Cache が必要。
        /// </summary>
        public static OptimizationResult Rejudge(string guid, TextureAnalysisSettings settings, CancellationToken cancellationToken)
        {
            using (TextureAnalysisRun run = CreateRejudgeRun(guid, settings, cancellationToken))
            {
                return run.RunToEnd();
            }
        }

        /// <summary>ステップ実行用の再判定。settings.Cache が必要。</summary>
        public static TextureAnalysisRun CreateRejudgeRun(string guid, TextureAnalysisSettings settings, CancellationToken cancellationToken)
        {
            if (settings.Cache == null)
            {
                throw new ArgumentException("再判定には settings.Cache が必要です。", nameof(settings));
            }

            OptimizationResult result = CreateResult(guid);
            return new TextureAnalysisRun(result, RejudgeSteps(result, settings, cancellationToken));
        }

        private static OptimizationResult CreateResult(string guid)
        {
            return new OptimizationResult { Guid = guid, Usage = TextureUsage.NotApplicable };
        }

        /// <summary>範囲確認 → 環境確認 → 設定による用途判定（インポート不要の部分）。解析を続けられなければ false。</summary>
        private static bool TryPrepare(OptimizationResult result, out AndroidEnvironmentReport environment, out AndroidImportSnapshot snapshot)
        {
            environment = null;
            snapshot = null;
            ScopeCheckResult scope = TextureTargetScope.ResolveGuid(result.Guid);
            result.AssetPath = scope.Path;
            if (!scope.IsInScope)
            {
                SetNotApplicable(result, "対象範囲外: " + scope.Describe());
                return false;
            }

            environment = AndroidEnvironmentValidator.Validate();
            if (!environment.CanAnalyze)
            {
                result.Status = OptimizationStatus.Failed;
                result.Reason = "解析できない環境: " + string.Join(" / ", environment.Problems);
                return false;
            }

            snapshot = AndroidImportSnapshot.Capture(result.Guid);
            UsageClassification classification = TextureUsageClassifier.ClassifyBySettings(snapshot);
            if (!classification.IsApplicable)
            {
                SetNotApplicable(result, classification.Reason);
                return false;
            }

            return true;
        }

        /// <summary>再判定の手順。yield する文字列は次に行う処理の名前（進捗表示用）。</summary>
        private static IEnumerable<string> RejudgeSteps(OptimizationResult result, TextureAnalysisSettings settings, CancellationToken cancellationToken)
        {
            if (!TryPrepare(result, out AndroidEnvironmentReport environment, out _))
            {
                yield break;
            }

            IReadOnlyList<double> knownCutoffs = settings.KnownCutoffs ?? Array.Empty<double>();
            List<double> metricCutoffs = knownCutoffs.Union(settings.Parameters.InformationalCutoffs).ToList();
            TextureCacheSession cache = OpenCache(result, settings, environment);
            if (!cache.TryRestoreCurrent(result, metricCutoffs))
            {
                result.Status = OptimizationStatus.NotAnalyzed;
                result.Reason = "未解析: 現在の入力・現行設定に対する現行の結果が保存されていない（Analyze が必要）";
                yield break;
            }

            result.Counters.IsCurrentFromCache = true;
            CacheOnlyEvaluator evaluator = new CacheOnlyEvaluator(cache.CreateCandidateEvaluator(result.Usage, metricCutoffs, CreateNoInnerEvaluator), result.Usage);
            foreach (CandidateRecord _ in CandidateSearch.SearchSteps(result, evaluator, CreatePolicy(result.Usage, knownCutoffs), settings.Profile, settings.Search, cancellationToken))
            {
                result.Counters.CandidateCacheHitCount = evaluator.HitCount;
                yield return StageRejudge;
            }

            result.Counters.CandidateCacheHitCount = evaluator.HitCount;
            ApplyUnknownCutoffIfNeeded(result, settings);
        }

        private static ICandidateEvaluator CreateNoInnerEvaluator()
        {
            throw new InvalidOperationException("再判定では候補を評価しない。");
        }

        private static IQualityPolicy CreatePolicy(TextureUsage usage, IReadOnlyList<double> knownCutoffs)
        {
            return usage == TextureUsage.ColorWithAlpha
                ? (IQualityPolicy)new AlphaQualityPolicy(knownCutoffs)
                : new ColorQualityPolicy();
        }

        private static void ApplyUnknownCutoffIfNeeded(OptimizationResult result, TextureAnalysisSettings settings)
        {
            bool isCutoffUnknown = settings.KnownCutoffs == null || settings.KnownCutoffs.Count == 0;
            if (result.Usage == TextureUsage.ColorWithAlpha && isCutoffUnknown)
            {
                ApplyUnknownCutoff(result);
            }
        }

        /// <summary>
        /// 解析の手順。yield する文字列は次に行う処理の名前（進捗表示用）。範囲確認・入力指紋の計算・キャッシュの照合と、
        /// 作業コピー用の設定スナップショットの取得は同じステップで行う（間に設定が変わって食い違わないようにするため）。
        /// </summary>
        private static IEnumerable<string> AnalyzeSteps(OptimizationResult result, TextureAnalysisSettings settings, CancellationToken cancellationToken)
        {
            if (!TryPrepare(result, out AndroidEnvironmentReport environment, out AndroidImportSnapshot snapshot))
            {
                yield break;
            }

            IReadOnlyList<double> knownCutoffs = settings.KnownCutoffs ?? Array.Empty<double>();
            List<double> metricCutoffs = knownCutoffs.Union(settings.Parameters.InformationalCutoffs).ToList();
            TextureCacheSession cache = OpenCache(result, settings, environment);

            using (AnalysisImportSession session = new AnalysisImportSession(snapshot, result.Counters, cache?.SourceFileSha256))
            {
                bool isSrgb;
                bool isRestored = cache != null && cache.TryRestoreCurrent(result, metricCutoffs);
                result.Counters.IsCurrentFromCache = isRestored;
                if (isRestored)
                {
                    isSrgb = cache.Source.isSrgb;
                }
                else
                {
                    yield return StageImportCurrent;
                    if (!TryImportCurrent(result, session, snapshot, settings, out CurrentImport current))
                    {
                        yield break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    yield return StagePrepareReference;
                    if (!TryEvaluateCurrent(result, session, snapshot, settings, metricCutoffs, current))
                    {
                        yield break;
                    }

                    isSrgb = current.IsSrgb;
                    cache?.StoreCurrent(result, isSrgb);
                }

                cancellationToken.ThrowIfCancellationRequested();
                yield return StageEvaluateCandidate;

                IQualityPolicy policy = CreatePolicy(result.Usage, knownCutoffs);
                int candidateLimit = CandidateSearch.GetCandidates(settings.Search.Mode).Count;
                Func<ICandidateEvaluator> createImporterEvaluator = () => CreateImporterEvaluator(result, settings, session, metricCutoffs, isSrgb, candidateLimit);
                CachedCandidateEvaluator cached = cache?.CreateCandidateEvaluator(result.Usage, metricCutoffs, createImporterEvaluator);
                ICandidateEvaluator evaluator = cached ?? createImporterEvaluator();
                foreach (CandidateRecord _ in CandidateSearch.SearchSteps(result, evaluator, policy, settings.Profile, settings.Search, cancellationToken))
                {
                    result.Counters.CandidateCacheHitCount = cached?.CacheHitCount ?? 0;
                    yield return StageEvaluateCandidate;
                }

                result.Counters.CandidateCacheHitCount = cached?.CacheHitCount ?? 0;
            }

            ApplyUnknownCutoffIfNeeded(result, settings);
        }

        private static TextureCacheSession OpenCache(OptimizationResult result, TextureAnalysisSettings settings, AndroidEnvironmentReport environment)
        {
            if (settings.Cache == null)
            {
                return null;
            }

            TextureCacheSession cache = TextureCacheSession.Open(settings.Cache, result.Guid, result.AssetPath, environment, settings.Parameters);
            result.Counters.IsCacheEnabled = true;
            result.Counters.CacheLoadStatus = cache.LoadStatus;
            return cache;
        }

        /// <summary>
        /// 現行版をインポートして復号し、寸法・形式を result に設定する。現行が ASTC LDR でなければ評価対象外として false。
        /// </summary>
        private static bool TryImportCurrent(
            OptimizationResult result,
            AnalysisImportSession session,
            AndroidImportSnapshot snapshot,
            TextureAnalysisSettings settings,
            out CurrentImport current)
        {
            // 現行版: 実インポート結果の形式で ASTC LDR であることを確認する（GetAutomaticFormat だけを信用しない）。
            current = null;
            Report(settings, result.AssetPath, StageImportCurrent);
            ImportedTexture imported = session.ImportCurrent();
            if (!AstcBlockFormat.TryFromTextureFormat(imported.Format, out AstcBlockFormat currentFormat))
            {
                SetNotApplicable(result, $"現行の Android 実効形式が ASTC LDR ではない（{imported.Format}）");
                result.CurrentFormat = imported.Format.ToString();
                return false;
            }

            result.Width = imported.Width;
            result.Height = imported.Height;
            result.MipCount = imported.MipCount;
            result.CurrentFormat = currentFormat.Name;
            result.CurrentQuality = snapshot.EffectiveCompressionQuality;
            result.CurrentBytes = AstcMemoryEstimator.CalculateTotalBytes(imported.Width, imported.Height, imported.MipCount, currentFormat);
            current = new CurrentImport(currentFormat, imported.IsSrgb, session.DecodeAllMips(imported));
            return true;
        }

        /// <summary>
        /// 非圧縮参照（Android を RGBA32 に明示、その他の設定は保持）をインポートし、用途と現行の指標を result に設定する。
        /// 参照と現行で寸法・mip・色空間が一致しなければ要確認として false。
        /// </summary>
        private static bool TryEvaluateCurrent(
            OptimizationResult result,
            AnalysisImportSession session,
            AndroidImportSnapshot snapshot,
            TextureAnalysisSettings settings,
            IReadOnlyList<double> metricCutoffs,
            CurrentImport current)
        {
            Report(settings, result.AssetPath, StagePrepareReference);
            if (!session.TryPrepareReference(result.Width, result.Height, result.MipCount, current.IsSrgb, settings.Parameters))
            {
                result.Status = OptimizationStatus.ReviewRequired;
                result.Reason = "参照（非圧縮）と現行で寸法・mip・色空間が一致しない";
                return false;
            }

            result.Usage = session.Reference.Usage;
            CompressionCandidate currentCandidate = new CompressionCandidate(current.Format, (CompressorQuality)snapshot.EffectiveCompressionQuality);
            result.BaselineMetrics = session.EvaluateMetrics(current.Mips, currentCandidate, result.CurrentBytes, metricCutoffs);
            current.Mips.Clear();
            return true;
        }

        /// <summary>
        /// 実インポートの候補評価器を作る。現行の結果をキャッシュから復元した場合は参照をまだ読んでいないので、
        /// ここで（不足候補の評価が必要になった時点で）インポートし、保存済みの寸法・色空間・用途と一致するか確認する。
        /// </summary>
        private static ICandidateEvaluator CreateImporterEvaluator(
            OptimizationResult result,
            TextureAnalysisSettings settings,
            AnalysisImportSession session,
            IReadOnlyList<double> metricCutoffs,
            bool isSrgb,
            int candidateLimit)
        {
            if (!session.HasReference)
            {
                Report(settings, result.AssetPath, "非圧縮参照のインポート");
                bool isPrepared = session.TryPrepareReference(result.Width, result.Height, result.MipCount, isSrgb, settings.Parameters);
                if (!isPrepared || session.Reference.Usage != result.Usage)
                {
                    throw new InvalidOperationException("保存済みの現行の結果と参照（非圧縮）の寸法・色空間・用途が一致しない");
                }
            }

            return session.CreateCandidateEvaluator(metricCutoffs, result.AssetPath, candidateLimit, settings.Progress);
        }

        /// <summary>
        /// アルファ付きで cutoff が不明な場合（仕様第6.5節）: 半透明としての判定結果は参考推奨とし、要確認にする。
        /// </summary>
        private static void ApplyUnknownCutoff(OptimizationResult result)
        {
            const string warning = "alpha cutoff が不明（マテリアルからの取得は未対応）。カットアウトで使う場合の境界変化は判定していない";
            result.Warnings.Add(warning);
            if (result.Status != OptimizationStatus.Recommend)
            {
                return;
            }

            result.ReferenceRecommendation = result.Recommended;
            result.Recommended = null;
            result.Status = OptimizationStatus.ReviewRequired;
            result.Reason = $"cutoff 不明のため要確認（半透明として評価した参考推奨: {result.ReferenceRecommendation.Value.Name}）";
        }

        private static void Report(TextureAnalysisSettings settings, string assetPath, string stage)
        {
            settings.Progress?.Invoke(new AnalysisProgressInfo { AssetPath = assetPath, Stage = stage });
        }

        private static void SetNotApplicable(OptimizationResult result, string reason)
        {
            result.Status = OptimizationStatus.NotApplicable;
            result.Usage = TextureUsage.NotApplicable;
            result.Reason = reason;
        }

        /// <summary>現行版のインポート結果（参照の準備と現行の評価を次のステップで行うため保持する）。</summary>
        private sealed class CurrentImport
        {
            public CurrentImport(AstcBlockFormat format, bool isSrgb, List<DecodedMip> mips)
            {
                Format = format;
                IsSrgb = isSrgb;
                Mips = mips;
            }

            public AstcBlockFormat Format { get; }

            public bool IsSrgb { get; }

            public List<DecodedMip> Mips { get; }
        }

        /// <summary>再判定用: 保存済みの測定値だけを返し、無ければ Missing（未評価）を返す評価器。</summary>
        private sealed class CacheOnlyEvaluator : ICandidateEvaluator
        {
            private const string MissingReason = "測定値が保存されていない（Analyze で評価が必要）";

            private readonly CachedCandidateEvaluator _cached;
            private readonly TextureUsage _usage;

            public CacheOnlyEvaluator(CachedCandidateEvaluator cached, TextureUsage usage)
            {
                _cached = cached;
                _usage = usage;
            }

            public int HitCount { get; private set; }

            public CandidateMetrics Evaluate(CompressionCandidate candidate, long payloadBytes, CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_cached.TryGetCached(candidate, payloadBytes, out CandidateMetrics metrics))
                {
                    HitCount++;
                    return metrics;
                }

                return CandidateMetrics.CreateMissing(candidate, payloadBytes, _usage, MissingReason);
            }
        }
    }
}
