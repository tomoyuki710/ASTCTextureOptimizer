using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>1 テクスチャの解析条件。</summary>
    public sealed class TextureAnalysisSettings
    {
        public QualityProfile Profile = QualityProfile.CreateStandard();
        public MetricsParameters Parameters = MetricsParameters.CreateDefault();
        public SearchSettings Search = new SearchSettings();

        /// <summary>
        /// 判定に使う alpha cutoff。null/空なら不明で、アルファ付きは半透明として判定する
        /// （マテリアルからの取得は当面行わないため、通常は空）。
        /// </summary>
        public IReadOnlyList<double> KnownCutoffs;

        /// <summary>進捗の通知先（任意）。同期インポートの前に呼ばれるので、処理中の内容を事前に表示できる。</summary>
        public Action<AnalysisProgressInfo> Progress;

        /// <summary>Local キャッシュ（仕様第10.2節）。null ならキャッシュを使わず、毎回インポートして評価する。</summary>
        public LocalCacheStore Cache;

        /// <summary>
        /// 探索とは別に評価する形式（比較ウィンドウの「評価する」用）。探索で評価済みの形式は何もしない。
        /// 判定（推奨・現行維持など）は変えず、その形式の記録だけを評価済みにする。
        /// </summary>
        public IReadOnlyList<CompressionCandidate> ExtraCandidates;

        /// <summary>
        /// 複数の素材で使い回す作業領域（解析のジョブ用）。null なら、素材ごとに作業領域を作って消す。
        /// 渡した側が、解析が終わった後に <see cref="ReusableTextureWorkspace.Release"/> で消すこと。
        /// 同じ作業領域を使う解析は、1 つずつ順に行うこと（作業コピーを使い回すため）。
        /// </summary>
        public ReusableTextureWorkspace Workspace;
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
        public static string StageImportCurrent => Loc.T("現行版のインポートと復号", "Importing and decoding the current version");
        public static string StagePrepareReference => Loc.T("非圧縮参照のインポートと現行版の画質評価", "Importing the uncompressed reference and evaluating the current version");
        public static string StageEvaluateCandidate => Loc.T("候補の圧縮・復号・画質評価", "Compressing, decoding and evaluating a candidate");
        public static string StageRejudge => Loc.T("保存済みの指標による再判定", "Re-judging with saved measurements");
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
            OptimizationResult result = CreateResult(guid, settings);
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
                throw new ArgumentException(Loc.T("再判定には settings.Cache が必要です。", "Re-judging requires settings.Cache."), nameof(settings));
            }

            OptimizationResult result = CreateResult(guid, settings);
            return new TextureAnalysisRun(result, RejudgeSteps(result, settings, cancellationToken));
        }

        private static OptimizationResult CreateResult(string guid, TextureAnalysisSettings settings)
        {
            return new OptimizationResult { Guid = guid, Usage = TextureUsage.NotApplicable, Profile = settings.Profile };
        }

        /// <summary>範囲確認 → 環境確認 → 設定による用途判定（インポート不要の部分）。解析を続けられなければ false。</summary>
        private static bool TryPrepare(OptimizationResult result, out AndroidEnvironmentReport environment, out AndroidImportSnapshot snapshot, out TextureUsage settingsUsage)
        {
            environment = null;
            snapshot = null;
            settingsUsage = TextureUsage.NotApplicable;
            ScopeCheckResult scope = TextureTargetScope.ResolveGuid(result.Guid);
            result.AssetPath = scope.Path;
            if (!scope.IsInScope)
            {
                SetNotApplicable(result, Loc.Text("対象範囲外: ", "Out of scope: ") + scope.Describe());
                return false;
            }

            environment = AndroidEnvironmentValidator.Validate();
            if (!environment.CanAnalyze)
            {
                result.Status = OptimizationStatus.Failed;
                result.Reason = Loc.Text("解析できない環境: ", "Cannot analyze in this environment: ") + LocText.Join(" / ", environment.ProblemTexts);
                return false;
            }

            snapshot = AndroidImportSnapshot.Capture(result.Guid);
            UsageClassification classification = TextureUsageClassifier.ClassifyBySettings(snapshot);
            if (!classification.IsApplicable)
            {
                SetNotApplicable(result, classification.Reason);
                return false;
            }

            settingsUsage = classification.Usage;
            return true;
        }

        /// <summary>再判定の手順。yield する文字列は次に行う処理の名前（進捗表示用）。</summary>
        private static IEnumerable<string> RejudgeSteps(OptimizationResult result, TextureAnalysisSettings settings, CancellationToken cancellationToken)
        {
            if (!TryPrepare(result, out AndroidEnvironmentReport environment, out _, out _))
            {
                yield break;
            }

            IReadOnlyList<double> knownCutoffs = settings.KnownCutoffs ?? Array.Empty<double>();
            List<double> metricCutoffs = knownCutoffs.Union(settings.Parameters.InformationalCutoffs).ToList();
            TextureCacheSession cache = OpenCache(result, settings, environment);
            if (cache.TryRestoreNonAstcCurrent(out string nonAstcFormat))
            {
                SetNonAstcCurrent(result, nonAstcFormat);
                yield break;
            }

            if (!cache.TryRestoreCurrent(result, metricCutoffs))
            {
                result.Status = OptimizationStatus.NotAnalyzed;
                result.Reason = Loc.Text(
                    "まだ解析していない（または画像・設定が変わった）。「選択した素材を解析」で測ると判定できる",
                    "Not analyzed yet (or the image or settings have changed). Measure with \"Analyze selected\" to judge");
                yield break;
            }

            result.Counters.IsCurrentFromCache = true;
            CachedCandidateEvaluator cached = cache.CreateCandidateEvaluator(result.Usage, metricCutoffs, CreateNoInnerEvaluator);
            CacheOnlyEvaluator evaluator = new CacheOnlyEvaluator(cached, result.Usage);
            IQualityPolicy policy = CreatePolicy(result.Usage, knownCutoffs);
            foreach (CandidateRecord _ in CandidateSearch.SearchSteps(result, evaluator, policy, settings.Profile, settings.Search, cancellationToken))
            {
                result.Counters.CandidateCacheHitCount = evaluator.HitCount;
                yield return StageRejudge;
            }

            FillCachedCandidates(result, cached, policy, settings.Profile, cancellationToken);
            result.Counters.CandidateCacheHitCount = evaluator.HitCount;
        }

        private static ICandidateEvaluator CreateNoInnerEvaluator()
        {
            throw new InvalidOperationException(Loc.T("再判定では候補を評価しない。", "Candidates are not evaluated when re-judging."));
        }

        private static IQualityPolicy CreatePolicy(TextureUsage usage, IReadOnlyList<double> knownCutoffs)
        {
            switch (usage)
            {
                case TextureUsage.ColorWithAlpha:
                    return new AlphaQualityPolicy(knownCutoffs);
                case TextureUsage.NormalMap:
                    return new NormalQualityPolicy();
                case TextureUsage.LinearData:
                    return new LinearDataQualityPolicy();
                default:
                    return new ColorQualityPolicy();
            }
        }

        /// <summary>
        /// 解析の手順。yield する文字列は次に行う処理の名前（進捗表示用）。範囲確認・入力指紋の計算・キャッシュの照合と、
        /// 作業コピー用の設定スナップショットの取得は同じステップで行う（間に設定が変わって食い違わないようにするため）。
        /// </summary>
        private static IEnumerable<string> AnalyzeSteps(OptimizationResult result, TextureAnalysisSettings settings, CancellationToken cancellationToken)
        {
            MetricsProfiling.Setup.Begin();
            bool isPrepared = TryPrepare(result, out AndroidEnvironmentReport environment, out AndroidImportSnapshot snapshot, out TextureUsage settingsUsage);
            MetricsProfiling.Setup.End();
            if (!isPrepared)
            {
                yield break;
            }

            IReadOnlyList<double> knownCutoffs = settings.KnownCutoffs ?? Array.Empty<double>();
            List<double> metricCutoffs = knownCutoffs.Union(settings.Parameters.InformationalCutoffs).ToList();
            TextureCacheSession cache = OpenCache(result, settings, environment);

            using (AnalysisImportSession session = new AnalysisImportSession(snapshot, result.Counters, cache?.SourceFileSha256, settings.Workspace))
            {
                session.IsHdrSource = settingsUsage == TextureUsage.HdrColor;
                if (cache != null && cache.TryRestoreNonAstcCurrent(out string nonAstcFormat))
                {
                    // 前回の解析で、今の設定が ASTC LDR ではないと分かっている（インポートしない）。
                    SetNonAstcCurrent(result, nonAstcFormat);
                    yield break;
                }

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
                        // 現行が ASTC LDR ではない（対象外）。次回インポートせずに判定できるよう保存する。
                        cache?.StoreNonAstcCurrent(result.CurrentFormat);
                        yield break;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    yield return StagePrepareReference;
                    if (!TryEvaluateCurrent(result, session, snapshot, settings, metricCutoffs, current, new ReferenceRequest(settingsUsage, environment.AndroidNormalMapEncoding)))
                    {
                        yield break;
                    }

                    isSrgb = current.IsSrgb;
                    cache?.StoreCurrent(result, isSrgb);
                }

                cancellationToken.ThrowIfCancellationRequested();
                yield return StageEvaluateCandidate;

                IQualityPolicy policy = CreatePolicy(result.Usage, knownCutoffs);
                int candidateLimit = CandidateSearch.GetCandidates(settings.Search.Mode, result.IsCurrentHdrFormat).Count;
                ReferenceRequest referenceRequest = new ReferenceRequest(settingsUsage, environment.AndroidNormalMapEncoding);
                Func<ICandidateEvaluator> createImporterEvaluator = () => CreateImporterEvaluator(result, settings, session, metricCutoffs, isSrgb, referenceRequest, candidateLimit);
                CachedCandidateEvaluator cached = cache?.CreateCandidateEvaluator(result.Usage, metricCutoffs, createImporterEvaluator);
                ICandidateEvaluator evaluator = cached ?? createImporterEvaluator();
                foreach (CandidateRecord _ in CandidateSearch.SearchSteps(result, evaluator, policy, settings.Profile, settings.Search, cancellationToken))
                {
                    result.Counters.CandidateCacheHitCount = cached?.CacheHitCount ?? 0;
                    yield return StageEvaluateCandidate;
                }

                if (cached != null)
                {
                    FillCachedCandidates(result, cached, policy, settings.Profile, cancellationToken);
                }

                bool isSearchCompleted = result.Status != OptimizationStatus.Cancelled;
                foreach (CompressionCandidate extra in settings.ExtraCandidates ?? Array.Empty<CompressionCandidate>())
                {
                    if (!isSearchCompleted || IsEvaluated(result, extra))
                    {
                        continue;
                    }

                    cancellationToken.ThrowIfCancellationRequested();
                    CandidateSearch.EvaluateAdditional(result, evaluator, policy, settings.Profile, extra, cancellationToken);
                    result.Counters.CandidateCacheHitCount = cached?.CacheHitCount ?? 0;
                    yield return StageEvaluateCandidate;
                }

                result.Counters.CandidateCacheHitCount = cached?.CacheHitCount ?? 0;
            }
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

            // 適用の直前に「解析の後に画像・設定が変わっていないか」を確かめるため、解析時の値を残す。
            result.SourceFingerprint = cache.Source.sourceFingerprint;
            result.CurrentSignature = cache.CurrentSignature;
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
            // ASTC HDR は、HDR の素材（.exr / .hdr）のときだけ扱う。LDR の画像を ASTC HDR にしている素材は、今までどおり対象外。
            bool isAstc = AstcBlockFormat.TryFromTextureFormat(imported.Format, out AstcBlockFormat currentFormat);
            bool isHandled = isAstc && (!currentFormat.IsHdr || session.IsHdrSource);
            if (!isHandled)
            {
                SetNonAstcCurrent(result, imported.Format.ToString(), session.IsHdrSource);
                return false;
            }

            result.Width = imported.Width;
            result.Height = imported.Height;
            result.MipCount = imported.MipCount;
            result.FaceCount = imported.FaceCount;
            result.CurrentFormat = currentFormat.Name;
            result.CurrentQuality = snapshot.EffectiveCompressionQuality;
            result.CurrentBytes = AstcMemoryEstimator.CalculateTotalBytes(imported.Width, imported.Height, imported.MipCount, currentFormat, imported.FaceCount);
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
            CurrentImport current,
            ReferenceRequest request)
        {
            Report(settings, result.AssetPath, StagePrepareReference);
            if (!session.TryPrepareReference(result.Width, result.Height, result.MipCount, result.FaceCount, current.IsSrgb, request.SettingsUsage, request.NormalEncoding, settings.Parameters))
            {
                result.Status = OptimizationStatus.ReviewRequired;
                result.Reason = Loc.Text(
                    "参照（非圧縮）と現行で寸法・mip・色空間が一致しない",
                    "The dimensions, mip or color space of the reference (uncompressed) and the current settings do not match");
                return false;
            }

            result.Usage = session.Reference.Usage;
            result.HdrExposures = session.Reference.Exposures;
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
            ReferenceRequest request,
            int candidateLimit)
        {
            if (!session.HasReference)
            {
                Report(settings, result.AssetPath, Loc.T("非圧縮参照のインポート", "Importing the uncompressed reference"));
                bool isPrepared = session.TryPrepareReference(result.Width, result.Height, result.MipCount, result.FaceCount, isSrgb, request.SettingsUsage, request.NormalEncoding, settings.Parameters);
                if (!isPrepared || session.Reference.Usage != result.Usage)
                {
                    throw new InvalidOperationException(Loc.T(
                        "保存済みの現行の結果と参照（非圧縮）の寸法・色空間・用途が一致しない",
                        "The dimensions, color space or usage of the saved current result and the reference (uncompressed) do not match"));
                }
            }

            return session.CreateCandidateEvaluator(metricCutoffs, result.AssetPath, candidateLimit, settings.Progress);
        }

        private static void Report(TextureAnalysisSettings settings, string assetPath, string stage)
        {
            settings.Progress?.Invoke(new AnalysisProgressInfo { AssetPath = assetPath, Stage = stage });
        }

        /// <summary>
        /// 探索で評価しなかった形式でも、保存済みの測定値があれば評価済みとして記録する（インポートしない。判定は変えない）。
        /// 比較ウィンドウで、前に「評価する」で測った形式などが「未評価」に戻らないようにするため。
        /// </summary>
        private static void FillCachedCandidates(OptimizationResult result, CachedCandidateEvaluator cached, IQualityPolicy policy, QualityProfile profile, CancellationToken cancellationToken)
        {
            bool isJudged = result.BaselineMetrics != null && result.Status != OptimizationStatus.Cancelled;
            if (!isJudged)
            {
                return;
            }

            CacheOnlyEvaluator cacheOnly = new CacheOnlyEvaluator(cached, result.Usage);
            List<CandidateRecord> pending = result.Candidates.Where(record => record.Outcome == CandidateOutcome.NotEvaluated).ToList();
            foreach (CandidateRecord record in pending)
            {
                if (cached.TryGetCached(record.Candidate, record.PayloadBytes, out _))
                {
                    CandidateSearch.EvaluateAdditional(result, cacheOnly, policy, profile, record.Candidate, cancellationToken);
                }
            }
        }

        private static bool IsEvaluated(OptimizationResult result, CompressionCandidate candidate)
        {
            CandidateRecord record = result.Candidates.FirstOrDefault(existing => existing.Candidate.Equals(candidate));
            return record?.Metrics != null && record.Metrics.Status == CandidateEvaluationStatus.Evaluated;
        }

        private static void SetNonAstcCurrent(OptimizationResult result, string effectiveFormat, bool isHdrSource = false)
        {
            LocText reason = isHdrSource
                ? Loc.Text($"現行の Android 実効形式が ASTC（LDR・HDR）ではない（{effectiveFormat}）", $"The current effective Android format is neither ASTC LDR nor ASTC HDR ({effectiveFormat})")
                : Loc.Text($"現行の Android 実効形式が ASTC LDR ではない（{effectiveFormat}）", $"The current effective Android format is not ASTC LDR ({effectiveFormat})");
            SetNotApplicable(result, reason);
            result.CurrentFormat = effectiveFormat;
        }

        private static void SetNotApplicable(OptimizationResult result, LocText reason)
        {
            result.Status = OptimizationStatus.NotApplicable;
            result.Usage = TextureUsage.NotApplicable;
            result.Reason = reason;
        }

        /// <summary>参照の準備に必要な、設定による用途と法線の Encoding。</summary>
        private readonly struct ReferenceRequest
        {
            public ReferenceRequest(TextureUsage settingsUsage, UnityEditor.NormalMapEncoding normalEncoding)
            {
                SettingsUsage = settingsUsage;
                NormalEncoding = normalEncoding;
            }

            public TextureUsage SettingsUsage { get; }

            public UnityEditor.NormalMapEncoding NormalEncoding { get; }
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
            private static readonly LocText MissingReason = Loc.Text("測定値が保存されていない（Analyze で評価が必要）", "No saved measurements (evaluate with \"Analyze selected\")");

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
