using System;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 推奨設定を適用したときの、元に戻すための記録（仕様第11章の復元 manifest）。適用の前に保存する。
    /// 同じ素材にもう一度適用しても「適用前」は最初のものを残す（いつでも元の状態に戻せる）。JsonUtility で読み書きする。
    /// </summary>
    [Serializable]
    public sealed class ApplyManifest
    {
        public const int CurrentSchemaVersion = 1;

        public int schemaVersion = CurrentSchemaVersion;
        public string guid;

        /// <summary>適用したときのパス（表示用。復元は GUID で現在のパスを探し直す）。</summary>
        public string assetPathAtApply;

        /// <summary>適用前の .meta と画像の SHA-256（復元後に .meta が元と一致するかの確認に使う）。</summary>
        public string originalMetaSha256;
        public string originalSourceSha256;

        /// <summary>適用前の .meta に Android の platform settings エントリがあったか（無かったときだけ、復元で Clear する）。</summary>
        public bool hadAndroidEntry;

        /// <summary>適用前の Android の設定（TextureImporterPlatformSettings の JsonUtility 表現。全値を持つ）。</summary>
        public string originalAndroidJson;

        /// <summary>適用前の実効の形式（表示用。例: ASTC_6x6）。</summary>
        public string originalFormat;

        /// <summary>最後に適用した形式・品質と、そのときの .meta の SHA-256（適用後に手で変えたか＝競合の検出に使う）。</summary>
        public string appliedFormat;
        public int appliedQuality;
        public string appliedMetaSha256;

        public string firstAppliedAtUtc;
        public string lastAppliedAtUtc;
    }
}
