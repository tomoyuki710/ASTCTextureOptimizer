using System;
using System.Collections.Generic;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 解析ジョブの実行役（仕様第9.1節）。実行中のジョブは 1 つだけで、ウィンドウではなくここが持つので、
    /// ウィンドウを閉じても続き、開き直すと同じジョブを表示できる。EditorApplication.update で少しずつ進め、
    /// 進捗を Unity 標準の Progress 表示にも出す。domain reload・Play Mode・ビルド・終了の直前には中断して状態を保存し、
    /// 自動では再開しない。
    /// </summary>
    [InitializeOnLoad]
    public static class AnalysisJobRunner
    {
        /// <summary>1 フレームあたりに使う時間の目安（ミリ秒）。1 つのインポートがこれより長い場合はその 1 つで戻る。</summary>
        public const double TickBudgetMilliseconds = 50;

        private const string ProgressIdKey = "AstcTextureOptimizer.AnalysisJobRunner.ProgressId";
        private const int NoProgress = -1;

        private static readonly AnalysisJobStateStore StateStore = new AnalysisJobStateStore();

        private static AnalysisJob _current;
        private static int _progressId = NoProgress;

        static AnalysisJobRunner()
        {
            AssemblyReloadEvents.beforeAssemblyReload += OnBeforeAssemblyReload;
            EditorApplication.playModeStateChanged += OnPlayModeStateChanged;
            EditorApplication.quitting += OnQuitting;
            EditorApplication.delayCall += OnEditorLoaded;
        }

        /// <summary>ジョブの状態が変わった（ウィンドウの再描画用）。</summary>
        public static event Action Changed;

        /// <summary>このセッションで最後に動かしたジョブ（domain reload 後は null）。</summary>
        public static AnalysisJob Current => _current;

        public static bool IsRunning => _current != null && _current.IsActive;

        /// <summary>最後に保存したジョブの状態（再開と表示に使う）。無い・壊れている場合は null。</summary>
        public static AnalysisJobState LoadLastState()
        {
            return StateStore.TryLoad(out AnalysisJobState state) ? state : null;
        }

        /// <summary>ジョブを始める。実行中・Play Mode 中は始めず false。</summary>
        public static bool TryStart(IReadOnlyList<string> guids, SearchSettings search, QualityProfile profile, AnalysisJobMode mode = AnalysisJobMode.Analyze)
        {
            if (!CanStart())
            {
                return false;
            }

            Begin(new AnalysisJob(guids, search, profile, new LocalCacheStore(), StateStore, mode));
            return true;
        }

        /// <summary>キャンセル・中断したジョブを、保存した対象と設定で再開する（キャッシュにより不足分だけを処理する）。</summary>
        public static bool TryResume()
        {
            AnalysisJobState state = LoadLastState();
            if (state == null || !state.CanResume || !CanStart())
            {
                return false;
            }

            Begin(AnalysisJob.CreateResumed(state, new LocalCacheStore(), StateStore));
            return true;
        }

        public static void RequestCancel()
        {
            if (IsRunning)
            {
                _current.RequestCancel();
                NotifyChanged();
            }
        }

        internal static void InterruptForBuild()
        {
            Interrupt(Loc.Text("ビルドのため中断", "Interrupted for a build"));
        }

        private static bool CanStart()
        {
            return !IsRunning && !EditorApplication.isPlayingOrWillChangePlaymode;
        }

        private static void Begin(AnalysisJob job)
        {
            _current?.Dispose();
            _current = job;
            if (job.IsActive)
            {
                StartProgress(job);
                EditorApplication.update -= OnUpdate;
                EditorApplication.update += OnUpdate;
            }

            NotifyChanged();
        }

        private static void OnUpdate()
        {
            if (IsRunning)
            {
                TickCurrent();
            }

            if (!IsRunning)
            {
                End();
            }

            NotifyChanged();
        }

        private static void TickCurrent()
        {
            try
            {
                _current.Tick(TickBudgetMilliseconds);
            }
            catch (Exception exception)
            {
                // テクスチャ単位の例外は結果に記録される。ここに来るのはジョブ自体の不具合なので、中断して記録する。
                Debug.LogException(exception);
                _current.Interrupt(Loc.Text("内部エラーのため中断: ", "Interrupted due to an internal error: ") + exception.Message);
            }

            ReportProgress(_current);
        }

        private static void End(bool mayReloadNext = false)
        {
            EditorApplication.update -= OnUpdate;
            FinishProgress(mayReloadNext);
        }

        private static void Interrupt(LocText reason)
        {
            if (!IsRunning)
            {
                return;
            }

            try
            {
                _current.Interrupt(reason);
            }
            catch (Exception exception)
            {
                // 作業領域の削除に失敗しても、次回の起動時の清掃で消える。
                Debug.LogException(exception);
            }

            // 中断のきっかけ（domain reload・Play Mode・終了）の多くは、次のフレームより先に reload が来る。
            End(true);
            NotifyChanged();
        }

        private static void OnBeforeAssemblyReload()
        {
            Interrupt(Loc.Text("スクリプトの再読み込み（domain reload）のため中断", "Interrupted for a script reload (domain reload)"));
        }

        private static void OnPlayModeStateChanged(PlayModeStateChange change)
        {
            if (change == PlayModeStateChange.ExitingEditMode)
            {
                Interrupt(Loc.Text("Play Mode に入るため中断", "Interrupted to enter Play Mode"));
            }
        }

        private static void OnQuitting()
        {
            Interrupt(Loc.Text("Editor の終了のため中断", "Interrupted because the Editor is closing"));
        }

        /// <summary>
        /// 起動時・domain reload 後の処理: 実行中のまま残った状態は異常終了などとみなして中断扱いにし（自動では再開しない）、
        /// 古い一時作業領域を削除する。
        /// </summary>
        private static void OnEditorLoaded()
        {
            AnalysisJobState state = LoadLastState();
            bool isStale = state != null && (state.status == AnalysisJobStatus.Running || state.status == AnalysisJobStatus.Cancelling);
            if (isStale && !IsRunning)
            {
                state.status = AnalysisJobStatus.Interrupted;
                state.SetReason(Loc.Text("Editor の終了・異常終了などで中断された（自動では再開しない）", "Interrupted because the Editor was closed or crashed (not resumed automatically)"));
                StateStore.Save(state);
            }

            if (!IsRunning)
            {
                RemoveLeftoverProgress();
                int deletedCount = TemporaryTextureWorkspace.CleanupStaleSessions();
                if (deletedCount > 0)
                {
                    Debug.Log(Loc.T(
                        $"[{nameof(AnalysisJobRunner)}] 古い一時作業領域を {deletedCount} 件削除しました。",
                        $"[{nameof(AnalysisJobRunner)}] Deleted {deletedCount} old temporary workspaces."));
                }
            }
        }

        private static void StartProgress(AnalysisJob job)
        {
            FinishProgress();
            _progressId = Progress.Start(
                Loc.T("ASTC Texture Optimizer: 解析", "ASTC Texture Optimizer: Analysis"),
                Loc.T($"0 / {job.TotalCount} 件", $"0 / {job.TotalCount} textures"),
                Progress.Options.None);
            SessionState.SetInt(ProgressIdKey, _progressId);
            Progress.RegisterCancelCallback(_progressId, OnProgressCancelRequested);
        }

        private static bool OnProgressCancelRequested()
        {
            RequestCancel();
            return true;
        }

        private static void ReportProgress(AnalysisJob job)
        {
            if (_progressId == NoProgress || !Progress.Exists(_progressId))
            {
                return;
            }

            string current = job.CurrentAssetPath != null ? $" / {job.CurrentAssetPath}" : string.Empty;
            Progress.Report(
                _progressId,
                job.Progress,
                Loc.T($"{job.ProcessedCount} / {job.TotalCount} 件{current}", $"{job.ProcessedCount} / {job.TotalCount} textures{current}"));
            Progress.SetStepLabel(_progressId, job.CurrentStage ?? string.Empty);
            double? remaining = job.EstimateRemainingSeconds();
            if (remaining.HasValue)
            {
                Progress.SetRemainingTime(_progressId, (long)remaining.Value);
            }
        }

        /// <param name="mayReloadNext">
        /// domain reload の直前の可能性がある（中断時）。削除は次のフレームで行われるため、reload が先に来ると項目が残る。
        /// その場合に reload 後の <see cref="RemoveLeftoverProgress"/> で消せるよう、SessionState の ID を残す。
        /// </param>
        private static void FinishProgress(bool mayReloadNext = false)
        {
            if (_progressId == NoProgress)
            {
                return;
            }

            if (Progress.Exists(_progressId))
            {
                Progress.Finish(_progressId, ToProgressStatus(_current));

                // 同期削除（Remove(id, true)）はしない。同じフレームの Report・Finish の通知が次のフレームに届くときに
                // 項目が無く、「Cannot get non-existing progress id」のログが出るため。
                Progress.Remove(_progressId);
            }

            _progressId = NoProgress;
            if (!mayReloadNext)
            {
                SessionState.EraseInt(ProgressIdKey);
            }
        }

        /// <summary>
        /// domain reload の前に片付けられなかった進捗表示を消す（二重表示を防ぐ）。reload 直後は C# 側の項目一覧が
        /// そろっていない可能性があるため、起動後の delayCall から呼ぶ。実行中のジョブがあるときは呼ばない（ID が新しいジョブのもの）。
        /// </summary>
        private static void RemoveLeftoverProgress()
        {
            int leftover = SessionState.GetInt(ProgressIdKey, NoProgress);
            if (leftover != NoProgress && Progress.Exists(leftover))
            {
                Progress.Remove(leftover);
            }

            SessionState.EraseInt(ProgressIdKey);
        }

        private static Progress.Status ToProgressStatus(AnalysisJob job)
        {
            if (job == null)
            {
                return Progress.Status.Canceled;
            }

            switch (job.Status)
            {
                case AnalysisJobStatus.Completed:
                    return job.FailedCount > 0 ? Progress.Status.Failed : Progress.Status.Succeeded;
                case AnalysisJobStatus.Running:
                    return Progress.Status.Running;
                default:
                    return Progress.Status.Canceled;
            }
        }

        private static void NotifyChanged()
        {
            Changed?.Invoke();
        }
    }

    /// <summary>ビルドの前に解析ジョブを中断する（仕様第9.1節: Build への遷移で安全に中断する）。</summary>
    internal sealed class AnalysisJobBuildGuard : IPreprocessBuildWithReport
    {
        public int callbackOrder => 0;

        public void OnPreprocessBuild(BuildReport report)
        {
            AnalysisJobRunner.InterruptForBuild();
        }
    }
}
