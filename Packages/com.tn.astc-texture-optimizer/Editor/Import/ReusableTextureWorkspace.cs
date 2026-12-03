using System;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 複数の素材の解析で使い回す作業領域（解析のジョブ用）。最初に必要になったときに作るので、
    /// キャッシュだけで済む解析では何も作らない。<see cref="Release"/> で消し、そのあとまた必要になれば作り直す。
    /// 異常終了などで残った場合は、<see cref="TemporaryTextureWorkspace.CleanupStaleSessions"/> が消す。
    /// Unity API を使うためメインスレッドで使うこと。
    /// </summary>
    public sealed class ReusableTextureWorkspace : IDisposable
    {
        private TemporaryTextureWorkspace _workspace;

        /// <summary>作業領域を作ってあるか。</summary>
        public bool IsCreated => _workspace != null;

        public TemporaryTextureWorkspace GetOrCreate()
        {
            if (_workspace == null)
            {
                MetricsProfiling.WorkspaceCreate.Begin();
                _workspace = TemporaryTextureWorkspace.Create();
                MetricsProfiling.WorkspaceCreate.End();
            }

            return _workspace;
        }

        /// <summary>作業領域を消す（作っていなければ何もしない）。</summary>
        public void Release()
        {
            if (_workspace == null)
            {
                return;
            }

            TemporaryTextureWorkspace workspace = _workspace;
            _workspace = null;
            MetricsProfiling.WorkspaceDelete.Begin();
            workspace.Dispose();
            MetricsProfiling.WorkspaceDelete.End();
        }

        public void Dispose()
        {
            Release();
        }
    }
}
