using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 解析ジョブ（仕様第9.1節）。開始時に固定した対象を 1 枚ずつ、ステップ実行で解析する。
    /// <see cref="Tick"/> を呼ぶたびに、時間の予算内でステップを進める（Editor を占有し続けないため）。
    /// キャンセルは次のステップの境界で止まり、評価済みの候補はキャッシュに残る。再開は同じ対象で新しいジョブを作り、
    /// キャッシュにより不足分だけを処理する。Unity API を使うためメインスレッドで使うこと。
    /// </summary>
    public sealed class AnalysisJob : IDisposable
    {
        /// <summary>残り時間を推定し始める条件（今回解析した件数と経過秒数）。</summary>
        private const int EstimateMinimumAnalyzedCount = 5;
        private const double EstimateMinimumElapsedSeconds = 30;

        private readonly AnalysisJobState _state;
        private readonly LocalCacheStore _cache;
        private readonly AnalysisJobStateStore _stateStore;
        private readonly Stopwatch _stopwatch = new Stopwatch();
        private readonly List<OptimizationResult> _results = new List<OptimizationResult>();

        /// <summary>ジョブの間使い回す作業領域（最初にインポートが必要になったときに作り、ジョブが止まるときに消す）。</summary>
        private readonly ReusableTextureWorkspace _workspace = new ReusableTextureWorkspace();

        private TextureAnalysisRun _currentRun;
        private int _nextIndex;

        /// <param name="stateStore">状態の保存先。null なら保存しない（テスト用）。</param>
        /// <param name="mode">1 テクスチャごとの処理（既定は解析。再判定は保存済みの測定値だけで判定し直す）。</param>
        public AnalysisJob(
            IReadOnlyList<string> guids,
            SearchSettings search,
            QualityProfile profile,
            LocalCacheStore cache,
            AnalysisJobStateStore stateStore,
            AnalysisJobMode mode = AnalysisJobMode.Analyze)
        {
            _cache = cache ?? throw new ArgumentNullException(nameof(cache));
            _stateStore = stateStore;
            _state = new AnalysisJobState
            {
                jobId = Guid.NewGuid().ToString("N"),
                status = AnalysisJobStatus.Running,
                mode = mode,
                startedAtUtc = DateTime.UtcNow.ToString("o"),
                search = Copy(search),
                profile = Copy(profile),
            };
            _state.guids.AddRange(guids);
            _stopwatch.Start();
            if (_state.guids.Count == 0)
            {
                // 対象 0 件はすぐ完了（ゼロ除算しない）。
                _state.status = AnalysisJobStatus.Completed;
                _stopwatch.Stop();
            }

            SaveState();
        }

        /// <summary>保存した状態（キャンセル・中断したジョブ）から、同じ対象・設定・処理の種類で新しいジョブを作る。</summary>
        public static AnalysisJob CreateResumed(AnalysisJobState state, LocalCacheStore cache, AnalysisJobStateStore stateStore)
        {
            return new AnalysisJob(state.guids, state.search, state.profile, cache, stateStore, state.mode);
        }

        public AnalysisJobMode Mode => _state.mode;

        public AnalysisJobStatus Status => _state.status;

        public LocText Reason => _state.GetReason();

        public bool IsActive => Status == AnalysisJobStatus.Running || Status == AnalysisJobStatus.Cancelling;

        public IReadOnlyList<string> Targets => _state.guids;

        public IReadOnlyList<OptimizationResult> Results => _results;

        public int TotalCount => _state.guids.Count;

        public int ProcessedCount => _state.processedCount;

        /// <summary>キャッシュだけで済んだ件数（インポート 0 回で判定できた件数）。</summary>
        public int CachedCount => _state.cachedCount;

        /// <summary>今回インポート・評価した件数。</summary>
        public int AnalyzedCount => _state.analyzedCount;

        public int SucceededCount => _state.succeededCount;

        public int FailedCount => _state.failedCount;

        /// <summary>評価対象外（NotApplicable）の件数。</summary>
        public int SkippedCount => _state.skippedCount;

        /// <summary>途中で止まった件数（キャンセル・中断時の処理中の 1 件、解析中に元画像が変わった件）。</summary>
        public int InterruptedCount => _state.interruptedCount;

        /// <summary>再判定で、判定に必要な測定値が無かった件数（「未解析」。解析すると測れる）。</summary>
        public int NotAnalyzedCount => _state.notAnalyzedCount;

        /// <summary>全体の進捗率（処理済み / 全対象）。後退しない。全対象 0 件なら 1。</summary>
        public float Progress => TotalCount == 0 ? 1f : (float)ProcessedCount / TotalCount;

        public TimeSpan Elapsed => _stopwatch.Elapsed;

        /// <summary>処理中のテクスチャのパス（無ければ null）。</summary>
        public string CurrentAssetPath => _currentRun?.Result.AssetPath;

        /// <summary>処理中のテクスチャの用途（判定前は NotApplicable）。</summary>
        public TextureUsage? CurrentUsage => _currentRun?.Result.Usage;

        /// <summary>次に行う処理の名前（無ければ null）。</summary>
        public string CurrentStage => _currentRun?.Stage;

        /// <summary>最後に評価を始めた候補などの詳細（無ければ null）。</summary>
        public AnalysisProgressInfo LastProgress { get; private set; }

        /// <summary>保存用の状態（読み取り専用として扱うこと）。</summary>
        public AnalysisJobState State => _state;

        /// <summary>残り時間の推定（秒）。十分な実測が無ければ null（「計算中」と表示する）。</summary>
        public double? EstimateRemainingSeconds()
        {
            bool hasSamples = AnalyzedCount >= EstimateMinimumAnalyzedCount && Elapsed.TotalSeconds >= EstimateMinimumElapsedSeconds;
            if (!hasSamples || ProcessedCount == 0)
            {
                return null;
            }

            return Elapsed.TotalSeconds / ProcessedCount * (TotalCount - ProcessedCount);
        }

        /// <summary>予算の時間内でステップを進める（1 ステップがこれより長い場合は 1 ステップで戻る）。</summary>
        public void Tick(double budgetMilliseconds)
        {
            if (Status == AnalysisJobStatus.Cancelling)
            {
                Stop(
                    AnalysisJobStatus.Cancelled,
                    Loc.Text(
                        "キャンセルされた（評価済みの候補は保存済み。Resume で続きから処理）",
                        "Cancelled (evaluated candidates are saved. Resume to continue)"));
                return;
            }

            if (Status != AnalysisJobStatus.Running)
            {
                return;
            }

            Stopwatch tick = Stopwatch.StartNew();
            do
            {
                StepOnce();
            }
            while (Status == AnalysisJobStatus.Running && tick.Elapsed.TotalMilliseconds < budgetMilliseconds);
        }

        /// <summary>
        /// 同じ素材の結果を差し替える（比較ウィンドウで追加の形式を評価したとき、一覧と開き直した比較にも反映するため）。
        /// 件数は数え直さない（判定は変わらないため）。同じ素材の結果が無ければ false。
        /// </summary>
        public bool TryReplaceResult(OptimizationResult result)
        {
            int index = _results.FindIndex(existing => existing.Guid == result.Guid);
            if (index < 0)
            {
                return false;
            }

            _results[index] = result;
            return true;
        }

        /// <summary>キャンセルを要求する。次の <see cref="Tick"/>（次の安全な境界）で止まる。</summary>
        public void RequestCancel()
        {
            if (Status == AnalysisJobStatus.Running)
            {
                _state.status = AnalysisJobStatus.Cancelling;
            }
        }

        /// <summary>その場で中断する（domain reload・Play Mode・ビルド・終了の直前）。状態は Interrupted として保存する。</summary>
        public void Interrupt(LocText reason)
        {
            if (IsActive)
            {
                Stop(AnalysisJobStatus.Interrupted, reason);
            }
        }

        public void Dispose()
        {
            DisposeCurrentRun();
            _workspace.Release();
        }

        private void StepOnce()
        {
            if (_currentRun == null)
            {
                if (_nextIndex >= TotalCount)
                {
                    Finish();
                    return;
                }

                string guid = _state.guids[_nextIndex];
                _currentRun = Mode == AnalysisJobMode.Rejudge
                    ? TextureAnalyzer.CreateRejudgeRun(guid, CreateSettings(), CancellationToken.None)
                    : TextureAnalyzer.CreateAnalysisRun(guid, CreateSettings(), CancellationToken.None);
            }

            if (!_currentRun.Step())
            {
                return;
            }

            Record(_currentRun.Result);
            DisposeCurrentRun();
            _nextIndex++;
            if (_nextIndex >= TotalCount)
            {
                Finish();
                return;
            }

            SaveState();
        }

        private TextureAnalysisSettings CreateSettings()
        {
            TextureAnalysisSettings settings = new TextureAnalysisSettings
            {
                Cache = _cache,
                Profile = Copy(_state.profile),
                Search = Copy(_state.search),
                Workspace = _workspace,
            };
            settings.Progress = OnAnalysisProgress;
            return settings;
        }

        private void OnAnalysisProgress(AnalysisProgressInfo info)
        {
            LastProgress = info;
        }

        private void Record(OptimizationResult result)
        {
            _results.Add(result);
            _state.processedCount++;
            switch (result.Status)
            {
                case OptimizationStatus.NotApplicable:
                    _state.skippedCount++;
                    return;
                case OptimizationStatus.Failed:
                    _state.failedCount++;
                    break;
                case OptimizationStatus.NotAnalyzed when Mode == AnalysisJobMode.Rejudge:
                    // 再判定の未解析は、測定値が無いだけ（止まったわけではない）。
                    _state.notAnalyzedCount++;
                    return;
                case OptimizationStatus.NotAnalyzed:
                case OptimizationStatus.Cancelled:
                    _state.interruptedCount++;
                    break;
                default:
                    _state.succeededCount++;
                    break;
            }

            // 判定まで済んだ件を、キャッシュだけで済んだもの（インポート 0 回）と今回解析したものに分ける。
            bool isJudged = result.Status != OptimizationStatus.Failed && result.Status != OptimizationStatus.NotAnalyzed;
            if (!isJudged || result.Status == OptimizationStatus.Cancelled)
            {
                return;
            }

            if (result.Counters.ImportCount == 0)
            {
                _state.cachedCount++;
            }
            else
            {
                _state.analyzedCount++;
            }
        }

        private void Finish()
        {
            _workspace.Release();
            _stopwatch.Stop();
            _state.status = AnalysisJobStatus.Completed;
            _state.SetReason(FailedCount > 0
                ? Loc.Text($"完了（失敗 {FailedCount} 件を含む）", $"Completed ({FailedCount} failed)")
                : Loc.Text("完了", "Completed"));
            SaveState();
        }

        private void Stop(AnalysisJobStatus status, LocText reason)
        {
            string interruptedPath = CurrentAssetPath;
            if (_currentRun != null)
            {
                // 処理中の 1 件は処理済みに数えない（再開時にもう一度処理する）。
                _state.interruptedCount++;
                DisposeCurrentRun();
            }

            _workspace.Release();
            _stopwatch.Stop();
            _state.status = status;
            _state.SetReason(interruptedPath != null
                ? reason + Loc.Text($"（処理中だった素材: {interruptedPath}）", $" (texture being processed: {interruptedPath})")
                : reason);
            SaveState();
        }

        private void DisposeCurrentRun()
        {
            if (_currentRun == null)
            {
                return;
            }

            TextureAnalysisRun run = _currentRun;
            _currentRun = null;
            run.Dispose();
        }

        private void SaveState()
        {
            _stateStore?.Save(_state);
        }

        private static SearchSettings Copy(SearchSettings source)
        {
            SearchSettings copy = source ?? new SearchSettings();
            return new SearchSettings { Mode = copy.Mode, FastestPassing = copy.FastestPassing, CompareAll = copy.CompareAll };
        }

        private static QualityProfile Copy(QualityProfile source)
        {
            QualityProfile profile = source ?? QualityProfile.CreateStandard();
            return UnityEngine.JsonUtility.FromJson<QualityProfile>(UnityEngine.JsonUtility.ToJson(profile));
        }
    }
}
