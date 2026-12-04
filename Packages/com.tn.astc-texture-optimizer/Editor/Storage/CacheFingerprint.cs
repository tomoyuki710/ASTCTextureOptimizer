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
    /// 元画像の内容、正規化した Import 設定、Unity 版と Android 環境、評価器の版と測定パラメータが同じなら同じ値になる。
    /// パスは含めない（移動・改名で維持）。
    /// Import 設定のうち Android のエントリは丸ごと除き、代わりに「実効の Android 設定」（override があればそのエントリ、
    /// 無ければ Default の値）を、探索対象の format・compressionQuality と override の有無を除いて加える。
    /// これにより、推奨の適用（override の新設）と復元（元のエントリに戻す）で入力指紋が変わらず、候補の測定値を使い回せる（仕様第10.4節）。
    /// </summary>
    public static class CacheFingerprint
    {
        /// <summary>2: Android のエントリを実効の設定で正規化（Phase 4）。</summary>
        public const int FingerprintVersion = 2;

        private const string AndroidPlatform = "Android";
        private const string PlatformSettingsSizePath = "m_PlatformSettings.Array.size";

        /// <summary>
        /// インポート結果として Unity が書く出力（実際に使った形式・品質など）。設定ではなく結果なので入力指紋に含めない
        /// （含めると、現行の形式・品質を変えただけで入力指紋が変わってしまう）。
        /// </summary>
        private const string OutputPathPrefix = "m_Output.";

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

            // 法線マップとデータ用テクスチャ（Phase 5）の評価器の版。色テクスチャの入力指紋は変えないよう、該当する素材にだけ加える。
            string usageEvaluator = DescribeUsageEvaluator(importer);
            if (usageEvaluator != null)
            {
                builder.Append("usageEvaluator=").Append(usageEvaluator).Append('\n');
            }

            return Sha256(builder.ToString());
        }

        /// <summary>法線マップの評価器の版（復号・指標を変えたら上げる。上げるとその用途の素材だけ測り直す）。</summary>
        public const int NormalEvaluatorVersion = 1;

        /// <summary>データ用テクスチャの評価器の版（考え方は <see cref="NormalEvaluatorVersion"/> と同じ）。</summary>
        public const int LinearDataEvaluatorVersion = 1;

        /// <summary>Import 設定から決まる用途の評価器の版。色テクスチャ（既存の評価器だけを使う）なら null。</summary>
        public static string DescribeUsageEvaluator(TextureImporter importer)
        {
            if (TextureUsageClassifier.IsHdrSource(importer.assetPath))
            {
                return "hdr:" + HdrExposure.EvaluatorVersion;
            }

            if (importer.textureType == TextureImporterType.NormalMap)
            {
                return "normal:" + NormalEvaluatorVersion;
            }

            bool isLinearData = importer.textureType == TextureImporterType.Default && !importer.sRGBTexture;
            return isLinearData ? "linear:" + LinearDataEvaluatorVersion : null;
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
                bool isDerived = path.StartsWith(OutputPathPrefix, System.StringComparison.Ordinal);
                if (!excluded.Contains(path) && !isDerived && !IsAndroidEntryPath(values, path))
                {
                    builder.Append(path).Append('=').Append(values[path]).Append('\n');
                }
            }

            builder.Append("effectiveAndroid=").Append(DescribeEffectiveAndroid(importer)).Append('\n');
            return Sha256(builder.ToString());
        }

        /// <summary>
        /// 現行の Android format / quality 設定の署名（入力指紋から除外した探索対象の部分だけ）。
        /// 入力指紋が同じで、これだけが変わった場合は候補を再利用し、現行の結果だけを取り直す。
        /// </summary>
        public static string ComputeCurrentSignature(TextureImporter importer)
        {
            // 実効の値で表す（override が無ければ形式は自動、品質は Default の値）。
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings(AndroidPlatform);
            TextureImporterPlatformSettings effective = android.overridden ? android : importer.GetDefaultPlatformTextureSettings();
            string format = android.overridden ? android.format.ToString() : "Automatic";
            return CreateCurrentSignature(android.overridden, format, effective.compressionQuality);
        }

        /// <summary>
        /// override の有無・形式の名前（TextureImporterFormat の名前。override が無ければ "Automatic"）・品質から、現行の署名を作る。
        /// 適用の記録（形式と品質）から「このツールが適用したままの設定」の署名を作るのにも使う。
        /// </summary>
        public static string CreateCurrentSignature(bool overridden, string format, int quality)
        {
            return Sha256($"overridden={overridden};format={format};quality={quality}");
        }

        /// <summary>
        /// 実効の Android 設定（override があればそのエントリ、無ければ Default）のうち、探索対象（format・compressionQuality）と
        /// override の有無を除いた値。override を「今効いている値」から作って適用すれば、適用の前後で同じになる。
        /// </summary>
        public static string DescribeEffectiveAndroid(TextureImporter importer)
        {
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings(AndroidPlatform);
            TextureImporterPlatformSettings effective = android.overridden ? android : importer.GetDefaultPlatformTextureSettings();
            return $"maxSize={effective.maxTextureSize};resize={effective.resizeAlgorithm};compression={effective.textureCompression};"
                + $"crunched={effective.crunchedCompression};alphaSplit={effective.allowsAlphaSplitting};"
                + $"etc2Fallback={effective.androidETC2FallbackOverride};ignoreSupport={effective.ignorePlatformSupport}";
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

        /// <summary>
        /// isReadable（作業コピーでだけ変える）と、platform settings の要素数（Android のエントリを新設すると増える）を除外する。
        /// </summary>
        private static HashSet<string> GetExcludedPaths(Dictionary<string, string> values)
        {
            return new HashSet<string> { "m_IsReadable", PlatformSettingsSizePath };
        }

        /// <summary>Android の platform settings エントリに属するプロパティか（実効の設定で置き換えるため除外する）。</summary>
        private static bool IsAndroidEntryPath(Dictionary<string, string> values, string path)
        {
            foreach (string prefix in GetAndroidEntryPrefixes(values))
            {
                if (path.StartsWith(prefix, System.StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private static IEnumerable<string> GetAndroidEntryPrefixes(Dictionary<string, string> values)
        {
            foreach (KeyValuePair<string, string> pair in values)
            {
                bool isAndroidEntry = pair.Key.EndsWith(".m_BuildTarget", System.StringComparison.Ordinal) && pair.Value == AndroidPlatform;
                if (isAndroidEntry)
                {
                    yield return pair.Key.Substring(0, pair.Key.Length - "m_BuildTarget".Length);
                }
            }
        }
    }
}
