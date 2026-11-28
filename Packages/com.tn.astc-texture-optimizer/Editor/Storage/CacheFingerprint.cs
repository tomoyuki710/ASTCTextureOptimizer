using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Security.Cryptography;
using System.Text;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// キャッシュの入力指紋（仕様第10.2節の SourceFingerprint）。
    /// 元画像の内容、正規化した Import 設定（Android の format / quality と isReadable は除外）、
    /// Unity 版と Android 環境、評価器の版と測定パラメータが同じなら同じ値になる。パスは含めない（移動・改名で維持）。
    /// </summary>
    public static class CacheFingerprint
    {
        public const int FingerprintVersion = 1;

        /// <param name="fileSha256">元ファイルの SHA-256（<see cref="ComputeFileSha256"/> の結果）。解析中の変更検知にも使うため呼び出し側で計算する。</param>
        public static string ComputeSourceFingerprint(string guid, string fileSha256, TextureImporter importer, AndroidEnvironmentReport environment, MetricsParameters parameters)
        {
            StringBuilder builder = new StringBuilder();
            builder.Append("fingerprint=").Append(FingerprintVersion).Append('\n');
            builder.Append("guid=").Append(guid).Append('\n');
            builder.Append("file=").Append(fileSha256).Append('\n');
            builder.Append("settings=").Append(ComputeSettingsSignature(importer)).Append('\n');
            builder.Append("environment=").Append(DescribeEnvironment(environment)).Append('\n');
            builder.Append("evaluator=").Append(MetricsParameters.EvaluatorVersion).Append('\n');
            builder.Append("parameters=").Append(JsonUtility.ToJson(parameters)).Append('\n');
            return Sha256(builder.ToString());
        }

        public static string ComputeFileSha256(string assetPath)
        {
            using (FileStream stream = File.OpenRead(assetPath))
            using (SHA256 sha = SHA256.Create())
            {
                return UnityImporterBackend.ToHex(sha.ComputeHash(stream));
            }
        }

        /// <summary>正規化した Import 設定の署名（キー順固定）。</summary>
        public static string ComputeSettingsSignature(TextureImporter importer)
        {
            Dictionary<string, string> values = ImporterSettingsComparer.Collect(importer);
            HashSet<string> excluded = GetExcludedPaths(values);
            StringBuilder builder = new StringBuilder();
            foreach (string path in values.Keys.OrderBy(key => key, System.StringComparer.Ordinal))
            {
                if (!excluded.Contains(path))
                {
                    builder.Append(path).Append('=').Append(values[path]).Append('\n');
                }
            }

            return Sha256(builder.ToString());
        }

        /// <summary>
        /// 現行の Android format / quality 設定の署名（入力指紋から除外した探索対象の部分だけ）。
        /// 入力指紋が同じで、これだけが変わった場合は候補を再利用し、現行の結果だけを取り直す。
        /// </summary>
        public static string ComputeCurrentSignature(TextureImporter importer)
        {
            Dictionary<string, string> values = ImporterSettingsComparer.Collect(importer);
            HashSet<string> targets = GetExcludedPaths(values);
            targets.Remove("m_IsReadable");
            StringBuilder builder = new StringBuilder();
            foreach (string path in targets.OrderBy(key => key, System.StringComparer.Ordinal))
            {
                if (values.TryGetValue(path, out string value))
                {
                    builder.Append(path).Append('=').Append(value).Append('\n');
                }
            }

            return Sha256(builder.ToString());
        }

        public static string DescribeEnvironment(AndroidEnvironmentReport environment)
        {
            return $"unity={environment.UnityVersion};subtarget={environment.AndroidSubtarget};override={environment.OverrideTextureCompression};"
                + $"color={environment.ColorSpace};normal={environment.AndroidNormalMapEncoding};formats={environment.AndroidTextureCompressionFormats}";
        }

        public static string Sha256(string text)
        {
            using (SHA256 sha = SHA256.Create())
            {
                return UnityImporterBackend.ToHex(sha.ComputeHash(Encoding.UTF8.GetBytes(text)));
            }
        }

        /// <summary>isReadable と、Android エントリの format / quality（探索対象）を除外する。</summary>
        private static HashSet<string> GetExcludedPaths(Dictionary<string, string> values)
        {
            HashSet<string> excluded = new HashSet<string> { "m_IsReadable" };
            foreach (KeyValuePair<string, string> pair in values)
            {
                bool isAndroidEntry = pair.Key.EndsWith(".m_BuildTarget", System.StringComparison.Ordinal) && pair.Value == "Android";
                if (!isAndroidEntry)
                {
                    continue;
                }

                string prefix = pair.Key.Substring(0, pair.Key.Length - "m_BuildTarget".Length);
                excluded.Add(prefix + "m_TextureFormat");
                excluded.Add(prefix + "m_CompressionQuality");
            }

            return excluded;
        }
    }
}
