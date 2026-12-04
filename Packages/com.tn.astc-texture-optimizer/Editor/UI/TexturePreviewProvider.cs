using System;
using System.Collections.Generic;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>圧縮（インポート）・復号・指標計算の呼び出し回数（仕様第9.2節(5): 準備後の操作では 0 回であること）。</summary>
    public sealed class PreviewOperationCounters
    {
        public int ImportCount;
        public int DecodeCount;
        public int MetricsCount;

        public int Total => ImportCount + DecodeCount + MetricsCount;
    }

    /// <summary>
    /// 比較ビュー用の画像のオンデマンド生成（仕様第9.2節(4)）。
    /// 明示的に要求された対象だけを一時評価アセットでインポートし、生データを保持する。元アセットは変更しない。
    /// 保持するのは指定された対象だけで、それ以外は Retain で解放する。
    /// </summary>
    public sealed class TexturePreviewProvider : IDisposable
    {
        private readonly Dictionary<PreviewTarget, PreviewImage> _images = new Dictionary<PreviewTarget, PreviewImage>();
        private bool _isDisposed;

        public TexturePreviewProvider(string guid)
        {
            Guid = guid;
        }

        public string Guid { get; }

        public PreviewOperationCounters Counters { get; } = new PreviewOperationCounters();

        public bool IsLoaded(PreviewTarget target)
        {
            return _images.ContainsKey(target);
        }

        /// <summary>対象を読み込む（未読み込みのときだけインポートする）。</summary>
        public PreviewImage Load(PreviewTarget target)
        {
            ThrowIfDisposed();
            if (_images.TryGetValue(target, out PreviewImage cached))
            {
                return cached;
            }

            PreviewImage image = Import(target);
            _images[target] = image;
            return image;
        }

        /// <summary>mip を取得する（未復号のときだけ復号する）。</summary>
        /// <param name="exposure">HDR の素材だけ: 掛ける露出（EV）。</param>
        public DecodedMip GetMip(PreviewImage image, int mipLevel, int exposure = 0)
        {
            ThrowIfDisposed();
            return image.GetMip(mipLevel, () => Counters.DecodeCount++, exposure);
        }

        /// <summary>指定した対象以外を解放する（素材や対象を切り替えたとき）。</summary>
        public void Retain(params PreviewTarget[] keep)
        {
            HashSet<PreviewTarget> keepSet = new HashSet<PreviewTarget>(keep);
            List<PreviewTarget> remove = new List<PreviewTarget>();
            foreach (PreviewTarget target in _images.Keys)
            {
                if (!keepSet.Contains(target))
                {
                    remove.Add(target);
                }
            }

            foreach (PreviewTarget target in remove)
            {
                _images.Remove(target);
            }
        }

        /// <summary>指標計算を行ったことを記録する（差分ヒートマップの作成時など）。</summary>
        public void RecordMetricsComputation()
        {
            Counters.MetricsCount++;
        }

        public void Dispose()
        {
            _images.Clear();
            _isDisposed = true;
        }

        private PreviewImage Import(PreviewTarget target)
        {
            // GUID から現在のパスを再解決して範囲を確認する（Capture 内で TextureTargetScope.ResolveGuid を通る）。
            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(Guid);
            using (TemporaryTextureWorkspace workspace = TemporaryTextureWorkspace.Create())
            {
                UnityImporterBackend backend = new UnityImporterBackend(workspace, snapshot);
                bool isHdrSource = TextureUsageClassifier.IsHdrSource(snapshot.AssetPath);
                ImportedTexture imported = ImportTarget(backend, target, isHdrSource);
                Counters.ImportCount++;

                byte[][] rawMips = new byte[imported.MipCount][];
                for (int mip = 0; mip < rawMips.Length; mip++)
                {
                    rawMips[mip] = imported.GetRawMip(mip);
                }

                return new PreviewImage(target, imported.Width, imported.Height, imported.Format, imported.IsSrgb, rawMips, imported.FaceCount, isHdrSource);
            }
        }

        private static ImportedTexture ImportTarget(UnityImporterBackend backend, PreviewTarget target, bool isHdrSource)
        {
            switch (target.Source)
            {
                case PreviewSource.Reference:
                    return backend.ImportReference(isHdrSource);
                case PreviewSource.Current:
                    return backend.ImportCurrent();
                default:
                    return backend.ImportCandidate(target.Candidate);
            }
        }

        private void ThrowIfDisposed()
        {
            if (_isDisposed)
            {
                throw new ObjectDisposedException(nameof(TexturePreviewProvider));
            }
        }
    }
}
