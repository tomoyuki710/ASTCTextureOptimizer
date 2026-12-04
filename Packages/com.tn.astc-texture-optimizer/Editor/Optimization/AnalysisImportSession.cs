using System;
using System.Collections.Generic;
using System.Threading;
using UnityEditor;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 解析 1 回分のインポート作業（一時評価アセットの作業領域、現行・参照・候補のインポートと復号、指標計算）。
    /// 作業領域は最初に必要になったときに作るので、キャッシュで足りる場合は何もインポートしない。
    /// Unity API を使うためメインスレッドで使うこと。
    /// </summary>
    internal sealed class AnalysisImportSession : IDisposable
    {
        private readonly AndroidImportSnapshot _snapshot;
        private readonly AnalysisCounters _counters;
        private readonly string _expectedSourceSha256;
        private readonly ReusableTextureWorkspace _sharedWorkspace;

        /// <summary>この解析だけの作業領域（使い回す作業領域を渡されていないとき）。終わったら消す。</summary>
        private TemporaryTextureWorkspace _workspace;
        private UnityImporterBackend _backend;
        private bool _isDisposed;

        /// <param name="expectedSourceSha256">
        /// 入力指紋に使った元ファイルの SHA-256。null 以外なら、作業コピーを作った直後に内容を照合し、
        /// 違えば <see cref="SourceChangedException"/> を投げる（解析中に元画像が変わった場合に古い指紋で保存しないため）。
        /// </param>
        /// <param name="sharedWorkspace">使い回す作業領域。null なら、この解析だけの作業領域を作って、終わったら消す。</param>
        public AnalysisImportSession(
            AndroidImportSnapshot snapshot,
            AnalysisCounters counters,
            string expectedSourceSha256 = null,
            ReusableTextureWorkspace sharedWorkspace = null)
        {
            _snapshot = snapshot;
            _counters = counters;
            _expectedSourceSha256 = expectedSourceSha256;
            _sharedWorkspace = sharedWorkspace;
        }

        /// <summary>準備済みの非圧縮参照（<see cref="TryPrepareReference"/> の成功後）。</summary>
        public PreparedReference Reference { get; private set; }

        public int ReferenceWidth { get; private set; }

        public int ReferenceHeight { get; private set; }

        public int ReferenceMipCount { get; private set; }

        public int ReferenceFaceCount { get; private set; }

        public bool IsReferenceSrgb { get; private set; }

        public bool HasReference => Reference != null;

        /// <summary>
        /// HDR の素材（用途が HdrColor）か。true なら、参照は RGBAHalf でインポートし、復号は HDR の値に戻す。
        /// 最初のインポートの前に設定すること。
        /// </summary>
        public bool IsHdrSource { get; set; }

        public ImportedTexture ImportCurrent()
        {
            _counters.ImportCount++;
            return GetBackend().ImportCurrent();
        }

        public List<DecodedMip> DecodeAllMips(ImportedTexture imported)
        {
            MetricsProfiling.Decode.Begin();
            List<DecodedMip> mips = new List<DecodedMip>();
            for (int mip = 0; mip < imported.MipCount; mip++)
            {
                mips.Add(IsHdrSource ? TextureDecodeBackend.DecodeHdrMip(imported, mip) : TextureDecodeBackend.DecodeMipViaGpu(imported, mip));
            }

            MetricsProfiling.Decode.End();

            _counters.DecodedMipCount += mips.Count;
            return mips;
        }

        /// <summary>
        /// 非圧縮参照（Android を RGBA32 に明示、その他の設定は保持）をインポートし、期待する寸法・mip・色空間と
        /// 一致すれば用途を判定して保持する。一致しなければ false。
        /// </summary>
        /// <param name="settingsUsage">Import 設定による用途（<see cref="TextureUsageClassifier.ClassifyBySettings"/> の結果）。</param>
        /// <param name="normalEncoding">Android の Normal Map Encoding（法線マップの復号に使う）。</param>
        public bool TryPrepareReference(int width, int height, int mipCount, int faceCount, bool isSrgb, TextureUsage settingsUsage, NormalMapEncoding normalEncoding, MetricsParameters parameters)
        {
            _counters.ImportCount++;
            ImportedTexture reference = GetBackend().ImportReference(IsHdrSource);
            bool isSizeSame = reference.Width == width && reference.Height == height;
            bool isLayoutSame = isSizeSame && reference.MipCount == mipCount && reference.FaceCount == faceCount;
            // HDR の参照（RGBAHalf）はリニアなので、色空間は比べない（RGBM の ASTC は sRGB の形式になる）。
            bool isColorSpaceSame = IsHdrSource || reference.IsSrgb == isSrgb;
            if (!isLayoutSame || !isColorSpaceSame)
            {
                return false;
            }

            MetricsProfiling.ReadReference.Begin();
            List<DecodedMip> referenceMips = new List<DecodedMip>();
            for (int mip = 0; mip < reference.MipCount; mip++)
            {
                referenceMips.Add(IsHdrSource ? TextureDecodeBackend.DecodeHdrMip(reference, mip) : TextureDecodeBackend.ReadUncompressedMip(reference, mip));
            }

            MetricsProfiling.ReadReference.End();
            _counters.DecodedMipCount += referenceMips.Count;
            MetricsProfiling.PrepareReference.Begin();
            TextureUsage usage = TextureUsageClassifier.ClassifyReference(settingsUsage, referenceMips);
            Reference = new PreparedReference(usage, referenceMips, parameters, normalEncoding);
            MetricsProfiling.PrepareReference.End();
            ReferenceWidth = reference.Width;
            ReferenceHeight = reference.Height;
            ReferenceMipCount = reference.MipCount;
            ReferenceFaceCount = reference.FaceCount;
            IsReferenceSrgb = IsHdrSource ? isSrgb : reference.IsSrgb;
            return true;
        }

        public CandidateMetrics EvaluateMetrics(List<DecodedMip> mips, CompressionCandidate candidate, long payloadBytes, IReadOnlyList<double> cutoffs)
        {
            ThrowIfNoReference();
            _counters.MetricsEvaluationCount++;
            MetricsProfiling.Metrics.Begin();
            CandidateMetrics metrics = MipMetricsAggregator.Evaluate(Reference, mips, candidate, payloadBytes, cutoffs);
            MetricsProfiling.Metrics.End();
            return metrics;
        }

        /// <summary>実インポート + 復号 + 指標の候補評価器を作る（参照を準備済みであること）。</summary>
        public ICandidateEvaluator CreateCandidateEvaluator(IReadOnlyList<double> cutoffs, string assetPath, int candidateLimit, Action<AnalysisProgressInfo> progress)
        {
            ThrowIfNoReference();
            return new ImporterCandidateEvaluator(this, cutoffs)
            {
                AssetPath = assetPath,
                CandidateLimit = candidateLimit,
                Progress = progress,
            };
        }

        public void Dispose()
        {
            if (_isDisposed)
            {
                return;
            }

            _isDisposed = true;
            MetricsProfiling.WorkspaceDelete.Begin();
            _workspace?.Dispose();
            MetricsProfiling.WorkspaceDelete.End();
        }

        private UnityImporterBackend GetBackend()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(AnalysisImportSession));
            }

            if (_backend != null)
            {
                return _backend;
            }

            UnityImporterBackend backend;
            if (_sharedWorkspace != null)
            {
                // 使い回す作業領域（解析のジョブ）。作業コピーの中身を入れ替えるだけで、終わっても消さない。
                TemporaryTextureWorkspace shared = _sharedWorkspace.GetOrCreate();
                MetricsProfiling.WorkingCopy.Begin();
                backend = new UnityImporterBackend(shared, _snapshot, true);
                MetricsProfiling.WorkingCopy.End();
            }
            else
            {
                MetricsProfiling.WorkspaceCreate.Begin();
                _workspace = TemporaryTextureWorkspace.Create();
                MetricsProfiling.WorkspaceCreate.End();
                MetricsProfiling.WorkingCopy.Begin();
                backend = new UnityImporterBackend(_workspace, _snapshot);
                MetricsProfiling.WorkingCopy.End();
            }

            bool isSourceChanged = _expectedSourceSha256 != null && CacheFingerprint.ComputeFileSha256(backend.WorkingAssetPath) != _expectedSourceSha256;
            if (isSourceChanged)
            {
                throw new SourceChangedException(_snapshot.AssetPath);
            }

            _backend = backend;
            return _backend;
        }

        private void ThrowIfNoReference()
        {
            if (Reference == null)
            {
                throw new InvalidOperationException(Loc.T("非圧縮参照が準備されていない。", "The uncompressed reference is not prepared."));
            }
        }

        private ImportedTexture ImportCandidate(CompressionCandidate candidate)
        {
            _counters.ImportCount++;
            _counters.CandidateImportCount++;
            return GetBackend().ImportCandidate(candidate);
        }

        /// <summary>
        /// 実インポート + 復号 + 指標の評価器。候補は毎回ソースファイルから再インポートし、1 つずつ評価して破棄する。
        /// </summary>
        private sealed class ImporterCandidateEvaluator : ICandidateEvaluator
        {
            private readonly AnalysisImportSession _session;
            private readonly IReadOnlyList<double> _cutoffs;
            private int _evaluatedCount;

            public ImporterCandidateEvaluator(AnalysisImportSession session, IReadOnlyList<double> cutoffs)
            {
                _session = session;
                _cutoffs = cutoffs;
            }

            public Action<AnalysisProgressInfo> Progress { get; set; }

            public string AssetPath { get; set; }

            public int CandidateLimit { get; set; }

            public CandidateMetrics Evaluate(CompressionCandidate candidate, long payloadBytes, CancellationToken cancellationToken)
            {
                _evaluatedCount++;
                Progress?.Invoke(new AnalysisProgressInfo
                {
                    AssetPath = AssetPath,
                    Stage = Loc.T("候補の圧縮・復号・画質評価", "Compressing, decoding and evaluating a candidate"),
                    Candidate = candidate.Format.Name,
                    CandidateIndex = _evaluatedCount,
                    CandidateLimit = CandidateLimit,
                });
                ImportedTexture imported = _session.ImportCandidate(candidate);
                if (imported.Format != candidate.Format.TextureFormat)
                {
                    return Fail(candidate, payloadBytes, Loc.Text($"インポート後の形式が要求と異なる（{imported.Format}）", $"The format after import differs from the requested one ({imported.Format})"));
                }

                bool isSizeSame = imported.Width == _session.ReferenceWidth && imported.Height == _session.ReferenceHeight;
                bool isLayoutSame = isSizeSame && imported.MipCount == _session.ReferenceMipCount && imported.FaceCount == _session.ReferenceFaceCount;
                if (!isLayoutSame || imported.IsSrgb != _session.IsReferenceSrgb)
                {
                    return Fail(candidate, payloadBytes, Loc.Text("寸法・mip・色空間が参照と一致しない", "The dimensions, mip or color space do not match the reference"));
                }

                if (imported.TotalBytes != payloadBytes)
                {
                    return Fail(candidate, payloadBytes, Loc.Text($"実ペイロード {imported.TotalBytes} が計算値 {payloadBytes} と異なる", $"The actual payload {imported.TotalBytes} differs from the calculated {payloadBytes}"));
                }

                List<DecodedMip> mips = _session.DecodeAllMips(imported);
                return _session.EvaluateMetrics(mips, candidate, payloadBytes, _cutoffs);
            }

            private CandidateMetrics Fail(CompressionCandidate candidate, long payloadBytes, LocText reason)
            {
                return CandidateMetrics.CreateFailed(candidate, payloadBytes, _session.Reference.Usage, reason);
            }
        }
    }
}
