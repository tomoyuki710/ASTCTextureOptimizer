namespace AstcTextureOptimizer.Editor
{
    /// <summary>1 テクスチャの解析で実際に行った処理の回数（実行統計。差分解析の確認に使う。共有データには含めない）。</summary>
    public sealed class AnalysisCounters
    {
        /// <summary>実インポートの回数（現行・参照・候補の合計）。</summary>
        public int ImportCount;

        /// <summary>候補の実インポートの回数。</summary>
        public int CandidateImportCount;

        /// <summary>復号（GPU 復号または非圧縮の読み出し）した mip の数。</summary>
        public int DecodedMipCount;

        /// <summary>画質指標を計算した回数（現行と候補の合計）。</summary>
        public int MetricsEvaluationCount;

        /// <summary>キャッシュを使ったか（設定で無効なら false）。</summary>
        public bool IsCacheEnabled;

        /// <summary>キャッシュファイルの読み込み結果（IsCacheEnabled のときだけ意味を持つ）。</summary>
        public CacheLoadStatus CacheLoadStatus;

        /// <summary>現行の結果（寸法・形式・現行の指標）をキャッシュから復元したか。</summary>
        public bool IsCurrentFromCache;

        /// <summary>候補の測定値をキャッシュから返した回数。</summary>
        public int CandidateCacheHitCount;
    }
}
