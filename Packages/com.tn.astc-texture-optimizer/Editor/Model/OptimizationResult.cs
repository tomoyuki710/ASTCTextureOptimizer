using System.Collections.Generic;

namespace AstcTextureOptimizer.Editor
{
    public enum OptimizationStatus
    {
        /// <summary>現行より小さく、画質基準を満たす候補がある。</summary>
        Recommend,

        /// <summary>現行設定を維持（合格候補なし、または現行が基準未満）。</summary>
        KeepCurrent,

        /// <summary>要確認（判定不能、cutoff 不明など）。自動適用しない。</summary>
        ReviewRequired,

        /// <summary>評価対象外（理由を表示）。</summary>
        NotApplicable,

        /// <summary>Compare モード: 全候補を評価して比較のみ行った（推奨・設定変更はしない）。</summary>
        Compared,

        /// <summary>キャンセルされた（成功として扱わない）。</summary>
        Cancelled,

        /// <summary>処理エラー。</summary>
        Failed,

        /// <summary>未解析: 判定に必要な測定値が保存されていない（再判定時）。Analyze で不足分を評価する必要がある。</summary>
        NotAnalyzed,

        /// <summary>
        /// 画質改善: 今の設定が画質の基準を満たさず、同じか大きい容量の形式なら満たす（その最小を Recommended に入れる）。
        /// 既存の値を変えないよう末尾に追加。
        /// </summary>
        ImproveQuality,
    }

    public enum CandidateOutcome
    {
        Passed,
        Rejected,
        Undeterminable,
        Failed,
        NotEvaluated,
    }

    /// <summary>候補 1 つの判定記録。未評価を合格扱いしないよう状態を区別する。</summary>
    public sealed class CandidateRecord
    {
        public CompressionCandidate Candidate;
        public long PayloadBytes;
        public CandidateOutcome Outcome;
        public List<LocText> Reasons = new List<LocText>();
        public CandidateMetrics Metrics;
    }

    /// <summary>1 テクスチャの解析結果（仕様第10.2節の Recommendation に相当）。</summary>
    public sealed class OptimizationResult
    {
        public string Guid;
        public string AssetPath;
        public TextureUsage Usage;
        public OptimizationStatus Status;
        public LocText Reason;

        /// <summary>使う人に見せる注意（平易な文。指標名や mip 番号は書かない）。</summary>
        public List<LocText> Warnings = new List<LocText>();

        /// <summary>開発・調査用の詳細（基準を外れた指標と値など）。画面には出さない。</summary>
        public List<LocText> Diagnostics = new List<LocText>();

        /// <summary>この結果の判定に使った画質の基準（比較ウィンドウで追加の形式を評価するときに同じ基準を使う）。</summary>
        public QualityProfile Profile;

        /// <summary>解析時の入力指紋（キャッシュ有効時のみ）。適用の直前に計算し直して、解析の後に変わっていないかを確かめる。</summary>
        public string SourceFingerprint;

        /// <summary>解析時の現行の形式・品質の署名（キャッシュ有効時のみ）。適用の直前の確認に使う。</summary>
        public string CurrentSignature;

        /// <summary>1 面の寸法（2D ではテクスチャの寸法）。</summary>
        public int Width;
        public int Height;
        public int MipCount;

        /// <summary>面の数。2D は 1、Cube は 6。指標と比較の画像は、面を左から右へ並べた 1 枚（幅は Width × FaceCount）で扱う。</summary>
        public int FaceCount = 1;

        public string CurrentFormat;

        /// <summary>今の形式が ASTC HDR か（候補は、今の形式と同じ系統の中だけで探す）。</summary>
        public bool IsCurrentHdrFormat => AstcBlockFormat.TryFromName(CurrentFormat, out AstcBlockFormat format) && format.IsHdr;

        /// <summary>HDR の素材（用途が HdrColor）だけ: 露出の範囲（EV、昇順、1 EV ごと）。それ以外は null。</summary>
        public int[] HdrExposures;

        public int CurrentQuality;
        public long CurrentBytes;
        public CandidateMetrics BaselineMetrics;

        /// <summary>Status が Recommend（容量削減）または ImproveQuality（画質改善）のときの提案する形式。</summary>
        public CompressionCandidate? Recommended;

        /// <summary>要確認時の参考推奨（自動適用不可）。例: アルファの cutoff 不明。</summary>
        public CompressionCandidate? ReferenceRecommendation;

        public long RecommendedBytes;

        public List<CandidateRecord> Candidates = new List<CandidateRecord>();

        /// <summary>解析の所要時間（秒）と、候補のインポート回数（実行統計。共有データには含めない）。</summary>
        public double ElapsedSeconds;
        public int CandidateImportCount;

        /// <summary>インポート・復号・指標計算・キャッシュ使用の回数。</summary>
        public AnalysisCounters Counters = new AnalysisCounters();

        public long SavedBytes => Status == OptimizationStatus.Recommend ? CurrentBytes - RecommendedBytes : 0;

        public double SavedPercent => CurrentBytes > 0 ? SavedBytes * 100.0 / CurrentBytes : 0;

        /// <summary>画質改善で増える容量（ImproveQuality のときだけ。同じ容量の形式なら 0）。</summary>
        public long IncreasedBytes => Status == OptimizationStatus.ImproveQuality ? RecommendedBytes - CurrentBytes : 0;

        public double IncreasedPercent => CurrentBytes > 0 ? IncreasedBytes * 100.0 / CurrentBytes : 0;
    }
}
