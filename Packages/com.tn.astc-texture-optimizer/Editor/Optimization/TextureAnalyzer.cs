using System;
using System.Collections.Generic;
using System.Diagnostics;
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
    /// Unity API を使うためメインスレッドで呼ぶこと。
    /// </summary>
    public static class TextureAnalyzer
    {
        public static OptimizationResult Analyze(string guid, TextureAnalysisSettings settings, CancellationToken cancellationToken)
        {
            Stopwatch stopwatch = Stopwatch.StartNew();
            OptimizationResult result = new OptimizationResult { Guid = guid, Usage = TextureUsage.NotApplicable };
            try
            {
                AnalyzeCore(result, settings, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                result.Status = OptimizationStatus.Cancelled;
                result.Recommended = null;
                result.Reason = "キャンセルされた";
            }
            catch (Exception exception)
            {
                result.Status = OptimizationStatus.Failed;
                result.Recommended = null;
                result.Reason = exception.GetType().Name + ": " + exception.Message;
            }

            result.ElapsedSeconds = stopwatch.Elapsed.TotalSeconds;
            return result;
        }

        private static void AnalyzeCore(OptimizationResult result, TextureAnalysisSettings settings, CancellationToken cancellationToken)
        {
            ScopeCheckResult scope = TextureTargetScope.ResolveGuid(result.Guid);
            result.AssetPath = scope.Path;
            if (!scope.IsInScope)
            {
                SetNotApplicable(result, "対象範囲外: " + scope.Describe());
                return;
            }

            AndroidEnvironmentReport environment = AndroidEnvironmentValidator.Validate();
            if (!environment.CanAnalyze)
            {
                result.Status = OptimizationStatus.Failed;
                result.Reason = "解析できない環境: " + string.Join(" / ", environment.Problems);
                return;
            }

            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(result.Guid);
            UsageClassification classification = TextureUsageClassifier.ClassifyBySettings(snapshot);
            if (!classification.IsApplicable)
            {
                SetNotApplicable(result, classification.Reason);
                return;
            }

            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot);

                // 現行版: 実インポート結果の形式で ASTC LDR であることを確認する（GetAutomaticFormat だけを信用しない）。
                Report(settings, result.AssetPath, "現行版のインポートと復号");
                ImportedTexture current = backend.ImportCurrent();
                if (!AstcBlockFormat.TryFromTextureFormat(current.Format, out AstcBlockFormat currentFormat))
                {
                    SetNotApplicable(result, $"現行の Android 実効形式が ASTC LDR ではない（{current.Format}）");
                    result.CurrentFormat = current.Format.ToString();
                    return;
                }

                result.Width = current.Width;
                result.Height = current.Height;
                result.MipCount = current.MipCount;
                result.CurrentFormat = currentFormat.Name;
                result.CurrentQuality = snapshot.EffectiveCompressionQuality;
                result.CurrentBytes = AstcMemoryEstimator.CalculateTotalBytes(current.Width, current.Height, current.MipCount, currentFormat);
                bool isCurrentSrgb = current.IsSrgb;
                List<DecodedMip> currentMips = DecodeAllMips(current);

                cancellationToken.ThrowIfCancellationRequested();

                // 非圧縮参照（Android を RGBA32 に明示、その他の設定は保持）。
                Report(settings, result.AssetPath, "非圧縮参照のインポート");
                ImportedTexture reference = backend.ImportReference();
                bool isLayoutSame = reference.Width == current.Width && reference.Height == current.Height && reference.MipCount == current.MipCount;
                if (!isLayoutSame || reference.IsSrgb != isCurrentSrgb)
                {
                    result.Status = OptimizationStatus.ReviewRequired;
                    result.Reason = "参照（非圧縮）と現行で寸法・mip・色空間が一致しない";
                    return;
                }

                List<DecodedMip> referenceMips = new List<DecodedMip>();
                for (int mip = 0; mip < reference.MipCount; mip++)
                {
                    referenceMips.Add(TextureDecodeBackend.ReadUncompressedMip(reference.Texture, mip));
                }

                result.Usage = TextureUsageClassifier.ClassifyAlpha(referenceMips);
                PreparedReference prepared = new PreparedReference(result.Usage, referenceMips, settings.Parameters);
                IReadOnlyList<double> knownCutoffs = settings.KnownCutoffs ?? Array.Empty<double>();
                List<double> metricCutoffs = knownCutoffs.Union(settings.Parameters.InformationalCutoffs).ToList();

                Report(settings, result.AssetPath, "現行版の画質評価");
                CompressionCandidate currentCandidate = new CompressionCandidate(currentFormat, (CompressorQuality)snapshot.EffectiveCompressionQuality);
                result.BaselineMetrics = MipMetricsAggregator.Evaluate(prepared, currentMips, currentCandidate, result.CurrentBytes, metricCutoffs);
                currentMips.Clear();

                IQualityPolicy policy = result.Usage == TextureUsage.ColorWithAlpha
                    ? (IQualityPolicy)new AlphaQualityPolicy(knownCutoffs)
                    : new ColorQualityPolicy();
                ImporterCandidateEvaluator evaluator = new ImporterCandidateEvaluator(backend, prepared, metricCutoffs, reference.Width, reference.Height, reference.MipCount, isCurrentSrgb)
                {
                    Progress = settings.Progress,
                    AssetPath = result.AssetPath,
                    CandidateLimit = CandidateSearch.GetCandidates(settings.Search.Mode).Count,
                };
                CandidateSearch.Search(result, evaluator, policy, settings.Profile, settings.Search, cancellationToken);
                result.CandidateImportCount = evaluator.ImportCount;
            }

            bool isCutoffUnknown = result.Usage == TextureUsage.ColorWithAlpha && (settings.KnownCutoffs == null || settings.KnownCutoffs.Count == 0);
            if (isCutoffUnknown)
            {
                ApplyUnknownCutoff(result);
            }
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

        private static List<DecodedMip> DecodeAllMips(ImportedTexture imported)
        {
            List<DecodedMip> mips = new List<DecodedMip>();
            for (int mip = 0; mip < imported.MipCount; mip++)
            {
                mips.Add(TextureDecodeBackend.DecodeMipViaGpu(imported.Texture, mip));
            }

            return mips;
        }

        /// <summary>
        /// 実インポート + 復号 + 指標の評価器。候補は毎回ソースファイルから再インポートし、1 つずつ評価して破棄する。
        /// </summary>
        private sealed class ImporterCandidateEvaluator : ICandidateEvaluator
        {
            private readonly UnityImporterBackend _backend;
            private readonly PreparedReference _reference;
            private readonly IReadOnlyList<double> _cutoffs;
            private readonly int _width;
            private readonly int _height;
            private readonly int _mipCount;
            private readonly bool _isSrgb;

            public ImporterCandidateEvaluator(UnityImporterBackend backend, PreparedReference reference, IReadOnlyList<double> cutoffs, int width, int height, int mipCount, bool isSrgb)
            {
                _backend = backend;
                _reference = reference;
                _cutoffs = cutoffs;
                _width = width;
                _height = height;
                _mipCount = mipCount;
                _isSrgb = isSrgb;
            }

            public int ImportCount { get; private set; }

            public Action<AnalysisProgressInfo> Progress { get; set; }

            public string AssetPath { get; set; }

            public int CandidateLimit { get; set; }

            public CandidateMetrics Evaluate(CompressionCandidate candidate, long payloadBytes, CancellationToken cancellationToken)
            {
                ImportCount++;
                Progress?.Invoke(new AnalysisProgressInfo
                {
                    AssetPath = AssetPath,
                    Stage = "候補の圧縮・復号・画質評価",
                    Candidate = candidate.Name,
                    CandidateIndex = ImportCount,
                    CandidateLimit = CandidateLimit,
                });
                ImportedTexture imported = _backend.ImportCandidate(candidate);
                if (imported.Format != candidate.Format.TextureFormat)
                {
                    return Fail(candidate, payloadBytes, $"インポート後の形式が要求と異なる（{imported.Format}）");
                }

                bool isLayoutSame = imported.Width == _width && imported.Height == _height && imported.MipCount == _mipCount;
                if (!isLayoutSame || imported.IsSrgb != _isSrgb)
                {
                    return Fail(candidate, payloadBytes, "寸法・mip・色空間が参照と一致しない");
                }

                if (imported.TotalBytes != payloadBytes)
                {
                    return Fail(candidate, payloadBytes, $"実ペイロード {imported.TotalBytes} が計算値 {payloadBytes} と異なる");
                }

                List<DecodedMip> mips = DecodeAllMips(imported);
                return MipMetricsAggregator.Evaluate(_reference, mips, candidate, payloadBytes, _cutoffs);
            }

            private CandidateMetrics Fail(CompressionCandidate candidate, long payloadBytes, string reason)
            {
                return CandidateMetrics.CreateFailed(candidate, payloadBytes, _reference.Usage, reason);
            }
        }
    }
}
