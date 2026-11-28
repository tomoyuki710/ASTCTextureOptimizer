using System;
using System.Collections.Generic;
using System.Diagnostics;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 1 テクスチャの解析・再判定をステップ実行する（解析ジョブが Editor へ制御を返しながら進めるため）。
    /// <see cref="Step"/> を呼ぶたびに 1 段階進む。終わる前に Dispose すると、作業領域を消して中断（Cancelled）にする。
    /// 評価済みの候補はその時点でキャッシュに保存済みなので、次の解析で再利用される。メインスレッドで使うこと。
    /// </summary>
    public sealed class TextureAnalysisRun : IDisposable
    {
        private readonly IEnumerator<string> _steps;
        private readonly Stopwatch _stopwatch = new Stopwatch();
        private bool _isDisposed;

        internal TextureAnalysisRun(OptimizationResult result, IEnumerable<string> steps)
        {
            Result = result;
            _steps = steps.GetEnumerator();
        }

        /// <summary>解析結果。<see cref="IsFinished"/> が true になるまでは途中の状態。</summary>
        public OptimizationResult Result { get; }

        /// <summary>次に行う処理の名前（進捗表示用）。開始前は null。</summary>
        public string Stage { get; private set; }

        public bool IsFinished { get; private set; }

        /// <summary>1 段階進める。終わったら（またはすでに終わっていたら）true。</summary>
        public bool Step()
        {
            if (IsFinished)
            {
                return true;
            }

            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(TextureAnalysisRun));
            }

            _stopwatch.Start();
            try
            {
                if (_steps.MoveNext())
                {
                    Stage = _steps.Current;
                    return false;
                }
            }
            catch (OperationCanceledException)
            {
                SetTerminal(OptimizationStatus.Cancelled, Loc.Text("キャンセルされた", "Cancelled"));
            }
            catch (SourceChangedException exception)
            {
                SetTerminal(OptimizationStatus.NotAnalyzed, exception.Text + Loc.Text("（何も保存していない。再解析が必要）", " (nothing was saved; analyze it again)"));
            }
            catch (Exception exception)
            {
                SetTerminal(OptimizationStatus.Failed, exception.GetType().Name + ": " + exception.Message);
            }
            finally
            {
                _stopwatch.Stop();
            }

            Finish();
            return true;
        }

        /// <summary>最後まで進めて結果を返す（同期実行用）。</summary>
        public OptimizationResult RunToEnd()
        {
            while (!Step())
            {
            }

            return Result;
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;

            // iterator の finally（using）が走り、作業領域が消える。
            _steps.Dispose();
            if (!IsFinished)
            {
                SetTerminal(OptimizationStatus.Cancelled, Loc.Text("中断された（評価済みの候補は保存済み）", "Interrupted (evaluated candidates are saved)"));
                Finish();
            }
        }

        private void SetTerminal(OptimizationStatus status, LocText reason)
        {
            Result.Status = status;
            Result.Recommended = null;
            Result.Reason = reason;
        }

        private void Finish()
        {
            IsFinished = true;
            Stage = null;
            Result.CandidateImportCount = Result.Counters.CandidateImportCount;
            Result.ElapsedSeconds = _stopwatch.Elapsed.TotalSeconds;
        }
    }
}
