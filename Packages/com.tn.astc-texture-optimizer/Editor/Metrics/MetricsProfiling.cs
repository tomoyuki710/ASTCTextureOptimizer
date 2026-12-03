using Unity.Profiling;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 解析の各段階の時間を測るための目印（Profiler ウィンドウと ProfilerRecorder で見える）。
    /// 記録していないときの負荷はごく小さい。計算の内容には関わらない。
    /// </summary>
    public static class MetricsProfiling
    {
        public const string Prefix = "AstcOptimizer.";

        public static readonly ProfilerMarker Import = new ProfilerMarker(Prefix + "Import");
        public static readonly ProfilerMarker ImportRead = new ProfilerMarker(Prefix + "ImportRead");
        public static readonly ProfilerMarker Setup = new ProfilerMarker(Prefix + "Setup");
        public static readonly ProfilerMarker WorkspaceCreate = new ProfilerMarker(Prefix + "WorkspaceCreate");
        public static readonly ProfilerMarker WorkingCopy = new ProfilerMarker(Prefix + "WorkingCopy");
        public static readonly ProfilerMarker WorkspaceDelete = new ProfilerMarker(Prefix + "WorkspaceDelete");
        public static readonly ProfilerMarker Decode = new ProfilerMarker(Prefix + "Decode");
        public static readonly ProfilerMarker ReadReference = new ProfilerMarker(Prefix + "ReadReference");
        public static readonly ProfilerMarker PrepareReference = new ProfilerMarker(Prefix + "PrepareReference");
        public static readonly ProfilerMarker Metrics = new ProfilerMarker(Prefix + "Metrics");
        public static readonly ProfilerMarker PrepareColor = new ProfilerMarker(Prefix + "PrepareColor");
        public static readonly ProfilerMarker DeltaE = new ProfilerMarker(Prefix + "DeltaE");
        public static readonly ProfilerMarker Histogram = new ProfilerMarker(Prefix + "Histogram");
        public static readonly ProfilerMarker Ssim = new ProfilerMarker(Prefix + "Ssim");
        public static readonly ProfilerMarker Tiles = new ProfilerMarker(Prefix + "Tiles");
        public static readonly ProfilerMarker SummedArea = new ProfilerMarker(Prefix + "SummedArea");
        public static readonly ProfilerMarker Gradient = new ProfilerMarker(Prefix + "Gradient");
        public static readonly ProfilerMarker Alpha = new ProfilerMarker(Prefix + "Alpha");
        public static readonly ProfilerMarker NormalDecode = new ProfilerMarker(Prefix + "NormalDecode");
        public static readonly ProfilerMarker Normal = new ProfilerMarker(Prefix + "Normal");
        public static readonly ProfilerMarker Channel = new ProfilerMarker(Prefix + "Channel");

        /// <summary>目印の名前の一覧（測る側が ProfilerRecorder を作るのに使う）。</summary>
        public static readonly string[] Names =
        {
            "Import", "ImportRead", "Setup", "WorkspaceCreate", "WorkingCopy", "WorkspaceDelete", "Decode", "ReadReference", "PrepareReference", "Metrics", "PrepareColor", "DeltaE", "Histogram",
            "Ssim", "Tiles", "SummedArea", "Gradient", "Alpha", "NormalDecode", "Normal", "Channel",
        };
    }
}
