using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    public enum ApplyOutcome
    {
        /// <summary>適用した。</summary>
        Applied,

        /// <summary>元に戻した。</summary>
        Restored,

        /// <summary>条件を満たさないため何もしなかった（理由を Message に入れる）。</summary>
        Skipped,

        /// <summary>適用の後に設定が手で変えられている（確認なしには戻さない）。</summary>
        Conflict,

        /// <summary>処理に失敗した（適用は元に戻した）。</summary>
        Failed,
    }

    /// <summary>適用・復元の 1 素材ぶんの結果。</summary>
    public sealed class ApplyReport
    {
        public ApplyReport(string guid, string assetPath, ApplyOutcome outcome, string message)
        {
            Guid = guid;
            AssetPath = assetPath;
            Outcome = outcome;
            Message = message;
        }

        public string Guid { get; }

        public string AssetPath { get; }

        public ApplyOutcome Outcome { get; }

        public string Message { get; }
    }

    /// <summary>
    /// 推奨設定の適用と、元の設定への復元（仕様第11章）。1 素材ずつ処理する。
    /// 適用: 事前確認 → 復元の記録を保存 → 今効いている Android 設定を土台に形式と品質だけを変えた override を設定 → 再インポート →
    /// 事後確認（実効の形式・寸法・mip 数）。事後確認に失敗したら、その素材を元に戻す。
    /// 復元: 記録した元の Android 設定をそのまま設定し直す（元のエントリが無かった場合だけ Clear）。適用の後に手で変えていれば競合として扱う。
    /// 範囲外（Assets 以外・一時作業領域）の素材は、どの操作でも変更しない。
    /// </summary>
    public sealed class TextureSettingsApplier
    {
        private const string AndroidPlatform = "Android";

        private readonly ApplyManifestStore _store;

        public TextureSettingsApplier(ApplyManifestStore store)
        {
            _store = store ?? throw new ArgumentNullException(nameof(store));
        }

        public ApplyManifestStore Store => _store;

        /// <summary>
        /// 適用・元に戻すで、ある素材の設定や記録が変わったとき（引数は GUID）。
        /// 解析ウィンドウと比較ウィンドウは、これを受けて「適用済み」の表示を読み直す（どちらのウィンドウから操作しても両方に反映する）。
        /// </summary>
        public static event Action<string> Changed;

        /// <summary>今、適用・復元できる状態か（解析ジョブの実行中・Play Mode・コンパイル中・Import の途中は不可）。</summary>
        public static bool CanModifyNow(out string reason)
        {
            if (AnalysisJobRunner.IsRunning)
            {
                reason = Loc.T("解析中は適用・元に戻すことはできません。", "Cannot apply or revert while analysis is running.");
                return false;
            }

            if (EditorApplication.isPlayingOrWillChangePlaymode)
            {
                reason = Loc.T("Play Mode 中は適用・元に戻すことはできません。", "Cannot apply or revert in Play Mode.");
                return false;
            }

            if (EditorApplication.isCompiling || EditorApplication.isUpdating)
            {
                reason = Loc.T(
                    "スクリプトのコンパイル中・アセットの更新中は適用・元に戻すことはできません。",
                    "Cannot apply or revert while scripts are compiling or assets are updating.");
                return false;
            }

            reason = null;
            return true;
        }

        /// <summary>適用できる提案か（推奨、または個別の操作での画質改善）。</summary>
        public static bool IsApplicable(OptimizationResult result, bool allowQualityImprovement)
        {
            if (result == null || !result.Recommended.HasValue)
            {
                return false;
            }

            return result.Status == OptimizationStatus.Recommend
                || (allowQualityImprovement && result.Status == OptimizationStatus.ImproveQuality);
        }

        /// <summary>推奨（または画質改善）の形式を、その素材の Android の設定に適用する。</summary>
        /// <param name="allowQualityImprovement">画質改善（容量が増える提案）も適用するか（個別の操作だけ true）。</param>
        public ApplyReport Apply(OptimizationResult result, bool allowQualityImprovement)
        {
            string guid = result?.Guid;
            if (!CanModifyNow(out string busy))
            {
                return Skip(guid, result?.AssetPath, busy);
            }

            if (!IsApplicable(result, allowQualityImprovement))
            {
                return Skip(guid, result?.AssetPath, Loc.T("適用できる推奨がありません。", "No recommendation to apply."));
            }

            return ApplyCore(result, result.Recommended.Value);
        }

        /// <summary>
        /// 「推奨をまとめて適用」用: すでに適用の記録がある素材（比較ウィンドウで別の形式を適用した素材など）は、上書きせずに飛ばす。
        /// 一覧の表示が読み直される前に押された場合でも、記録の保存先を直接確かめるので上書きしない。
        /// </summary>
        public ApplyReport ApplyRecommendedIfNotApplied(OptimizationResult result)
        {
            if (result != null && _store.Exists(result.Guid))
            {
                return Skip(
                    result.Guid,
                    result.AssetPath,
                    Loc.T(
                        "すでに適用済みのため、上書きしません（変えるときは、行の「元に戻す」で戻してから適用してください）。",
                        "Already applied, so it is not overwritten (to change it, first revert it with \"Revert\" on the row)."));
            }

            return Apply(result, false);
        }

        /// <summary>
        /// 指定した形式を、その素材の Android の設定に適用する（比較ウィンドウの各ペインの「適用」）。判定（推奨かどうか）は問わない。
        /// このツールで適用した後なら、同じ解析結果のまま別の形式に適用し直せる（元の設定は最初の適用の記録のまま）。
        /// </summary>
        public ApplyReport ApplyCandidate(OptimizationResult result, CompressionCandidate candidate)
        {
            if (!CanModifyNow(out string busy))
            {
                return Skip(result?.Guid, result?.AssetPath, busy);
            }

            if (result == null)
            {
                return Skip(null, null, Loc.T("適用する解析結果がありません。", "No analysis result to apply."));
            }

            return ApplyCore(result, candidate);
        }

        private ApplyReport ApplyCore(OptimizationResult result, CompressionCandidate candidate)
        {
            ApplyReport report = ApplyCoreWithoutNotify(result, candidate);
            NotifyChanged(report);
            return report;
        }

        private ApplyReport ApplyCoreWithoutNotify(OptimizationResult result, CompressionCandidate candidate)
        {
            string guid = result.Guid;
            if (!TryResolveWritable(guid, out string path, out string reason))
            {
                return Skip(guid, path ?? result.AssetPath, reason);
            }

            TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
            if (importer == null)
            {
                return Skip(guid, path, Loc.T("テクスチャの Import 設定を読めません。", "Cannot read the texture's Import settings."));
            }

            if (!IsUnchangedSinceAnalysis(result, path, importer, out reason))
            {
                return Skip(guid, path, reason);
            }

            Texture before = TextureFaces.Load(path);
            if (before == null)
            {
                return Skip(guid, path, Loc.T("テクスチャを読み込めません。", "Cannot load the texture."));
            }

            int width = before.width;
            int height = before.height;
            int mipCount = before.mipmapCount;

            // 変更の前に、元に戻すための記録を保存する（同じ素材への 2 回目の適用では、最初の「適用前」を残す）。
            ApplyManifest manifest = CreateOrUpdateManifest(guid, path, importer, result, candidate);
            _store.Save(manifest);

            try
            {
                importer.SetPlatformTextureSettings(CreateOverride(importer, candidate));
                importer.SaveAndReimport();
            }
            catch (Exception exception)
            {
                string restoreNote = TryRestoreAfterFailure(guid, path, manifest);
                return new ApplyReport(
                    guid,
                    path,
                    ApplyOutcome.Failed,
                    Loc.T($"適用に失敗しました: {exception.Message}{restoreNote}", $"Failed to apply: {exception.Message}{restoreNote}"));
            }

            if (!IsAppliedAsExpected(path, candidate, width, height, mipCount, out string mismatch))
            {
                string restoreNote = TryRestoreAfterFailure(guid, path, manifest);
                return new ApplyReport(
                    guid,
                    path,
                    ApplyOutcome.Failed,
                    Loc.T($"適用後の確認で想定と違いました（{mismatch}）。{restoreNote}", $"The check after applying found unexpected results ({mismatch}).{restoreNote}"));
            }

            manifest.appliedMetaSha256 = ComputeMetaSha256(path);
            _store.Save(manifest);
            return new ApplyReport(
                guid,
                path,
                ApplyOutcome.Applied,
                Loc.T($"{candidate.Format.Name}（画質優先）を適用しました。", $"Applied {candidate.Format.Name} (quality first)."));
        }

        /// <summary>適用前の設定に戻す。</summary>
        /// <param name="force">適用の後に設定が手で変えられていても戻す（確認ダイアログで「戻す」を選んだとき）。</param>
        public ApplyReport Restore(string guid, bool force)
        {
            ApplyReport report = RestoreWithoutNotify(guid, force);
            NotifyChanged(report);
            return report;
        }

        private ApplyReport RestoreWithoutNotify(string guid, bool force)
        {
            if (!CanModifyNow(out string busy))
            {
                return Skip(guid, null, busy);
            }

            if (!_store.TryLoad(guid, out ApplyManifest manifest))
            {
                return Skip(
                    guid,
                    null,
                    Loc.T(
                        "元に戻すための記録がありません（Library を消した場合などは、Git などで戻してください）。",
                        "No record to revert from (if the Library folder was deleted, revert with Git or similar)."));
            }

            if (!TryResolveWritable(guid, out string path, out string reason))
            {
                return Skip(guid, path ?? manifest.assetPathAtApply, reason);
            }

            bool isChangedAfterApply = manifest.appliedMetaSha256 != null && ComputeMetaSha256(path) != manifest.appliedMetaSha256;
            if (isChangedAfterApply && !force)
            {
                return new ApplyReport(
                    guid,
                    path,
                    ApplyOutcome.Conflict,
                    Loc.T(
                        "適用の後に Import 設定が変更されています。元に戻すと、その変更のうち Android の設定も元に戻ります。",
                        "The Import settings were changed after applying. Reverting also reverts the Android part of those changes."));
            }

            if (!TryRestoreSettings(path, manifest, out string error))
            {
                return new ApplyReport(guid, path, ApplyOutcome.Failed, Loc.T("元に戻せませんでした: ", "Could not revert: ") + error);
            }

            bool isIdentical = ComputeMetaSha256(path) == manifest.originalMetaSha256;
            _store.Delete(guid);
            string note = isIdentical ? string.Empty : Loc.T("（Android 以外の設定の変更は残っています）", " (changes to non-Android settings remain)");
            return new ApplyReport(
                guid,
                path,
                ApplyOutcome.Restored,
                Loc.T(
                    $"{manifest.originalFormat ?? "元の設定"} に戻しました{note}。",
                    $"Reverted to {manifest.originalFormat ?? "the original settings"}{note}."));
        }

        /// <summary>設定か記録が変わった可能性がある結果（適用・元に戻す・失敗して戻した）なら、Changed を発火させる。</summary>
        private static void NotifyChanged(ApplyReport report)
        {
            bool isChanged = report.Outcome == ApplyOutcome.Applied || report.Outcome == ApplyOutcome.Restored || report.Outcome == ApplyOutcome.Failed;
            if (isChanged && !string.IsNullOrEmpty(report.Guid))
            {
                Changed?.Invoke(report.Guid);
            }
        }

        public static string ComputeMetaSha256(string assetPath)
        {
            return CacheFingerprint.ComputeFileSha256(assetPath + ".meta");
        }

        /// <summary>今の現行の署名が、このツールが最後に適用した形式・品質のままか（適用の記録から作った署名と比べる）。</summary>
        private bool IsAsLastApplied(string guid, string currentSignature)
        {
            if (!_store.TryLoad(guid, out ApplyManifest manifest) || string.IsNullOrEmpty(manifest.appliedFormat))
            {
                return false;
            }

            return currentSignature == CacheFingerprint.CreateCurrentSignature(true, manifest.appliedFormat, manifest.appliedQuality);
        }

        /// <summary>
        /// 今効いている Android 設定（override があればそのエントリ、無ければ Default）を土台に、
        /// override を有効にして形式と品質だけを変える（最大サイズなど他の値は今効いている値のまま。仕様第5.2節・第11章）。
        /// </summary>
        public static TextureImporterPlatformSettings CreateOverride(TextureImporter importer, CompressionCandidate candidate)
        {
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings(AndroidPlatform);
            TextureImporterPlatformSettings effective = android.overridden ? android : importer.GetDefaultPlatformTextureSettings();
            TextureImporterPlatformSettings settings = new TextureImporterPlatformSettings();
            effective.CopyTo(settings);
            settings.name = AndroidPlatform;
            settings.overridden = true;
            settings.format = candidate.Format.ImporterFormat;
            settings.compressionQuality = (int)candidate.Quality;
            return settings;
        }

        private ApplyManifest CreateOrUpdateManifest(string guid, string path, TextureImporter importer, OptimizationResult result, CompressionCandidate candidate)
        {
            string now = DateTime.UtcNow.ToString("o");
            if (!_store.TryLoad(guid, out ApplyManifest manifest))
            {
                manifest = new ApplyManifest
                {
                    guid = guid,
                    originalMetaSha256 = ComputeMetaSha256(path),
                    originalSourceSha256 = CacheFingerprint.ComputeFileSha256(path),
                    hadAndroidEntry = HasAndroidEntry(importer),
                    originalAndroidJson = JsonUtility.ToJson(importer.GetPlatformTextureSettings(AndroidPlatform)),
                    originalFormat = result.CurrentFormat,
                    firstAppliedAtUtc = now,
                };
            }

            manifest.assetPathAtApply = path;
            manifest.appliedFormat = candidate.Format.Name;
            manifest.appliedQuality = (int)candidate.Quality;
            manifest.appliedMetaSha256 = null;
            manifest.lastAppliedAtUtc = now;
            return manifest;
        }

        /// <summary>
        /// 解析の後に画像・設定が変わっていないか（解析時の入力指紋と現行の署名を、今の値と比べる）。
        /// 現行の署名が違っても、今の Android の設定が「このツールが最後に適用したまま」（記録の形式・品質、override あり）なら許す
        /// （解析の後に変わったのはこのツールの適用だけなので、同じ解析結果のまま別の形式に適用し直せる）。手で変えた設定は許さない。
        /// </summary>
        private bool IsUnchangedSinceAnalysis(OptimizationResult result, string path, TextureImporter importer, out string reason)
        {
            bool hasAnalysisRecord = !string.IsNullOrEmpty(result.SourceFingerprint) && !string.IsNullOrEmpty(result.CurrentSignature);
            if (!hasAnalysisRecord)
            {
                reason = Loc.T("解析の記録がないため適用できません。解析し直してください。", "Cannot apply because there is no analysis record. Analyze again.");
                return false;
            }

            AndroidEnvironmentReport environment = AndroidEnvironmentValidator.Validate();
            if (!environment.CanAnalyze)
            {
                reason = Loc.T("環境に問題があるため適用できません: ", "Cannot apply because of environment problems: ") + string.Join(" / ", environment.Problems);
                return false;
            }

            string fingerprint = CacheFingerprint.ComputeSourceFingerprint(
                result.Guid, CacheFingerprint.ComputeFileSha256(path), importer, environment, MetricsParameters.CreateDefault());
            string currentSignature = CacheFingerprint.ComputeCurrentSignature(importer);
            bool isSameSettings = currentSignature == result.CurrentSignature || IsAsLastApplied(result.Guid, currentSignature);
            bool isSame = fingerprint == result.SourceFingerprint && isSameSettings;
            reason = isSame
                ? null
                : Loc.T(
                    "解析の後に画像か設定が変わったため適用できません。解析し直してください。",
                    "Cannot apply because the image or settings changed after analysis. Analyze again.");
            return isSame;
        }

        /// <summary>範囲内で、画像と .meta が書き込めるか（GUID から今のパスを引き直す）。</summary>
        private static bool TryResolveWritable(string guid, out string path, out string reason)
        {
            ScopeCheckResult scope = TextureTargetScope.ResolveGuid(guid);
            path = scope.Path;
            if (!scope.IsInScope)
            {
                reason = Loc.T("対象範囲外のため変更しません: ", "Not changed because it is out of scope: ") + scope.Describe();
                return false;
            }

            if (IsReadOnly(path) || IsReadOnly(path + ".meta"))
            {
                reason = Loc.T(
                    "ファイルが読み取り専用のため変更しません（バージョン管理でロックされていないか確認してください）。",
                    "Not changed because the file is read-only (check that it is not locked by version control).");
                return false;
            }

            reason = null;
            return true;
        }

        private static bool IsReadOnly(string path)
        {
            return File.Exists(path) && (File.GetAttributes(path) & FileAttributes.ReadOnly) != 0;
        }

        /// <summary>再インポートの結果が、適用した形式・元と同じ寸法・mip 数になっているか（AssetPostprocessor による書き換えなどの検出）。</summary>
        private static bool IsAppliedAsExpected(string path, CompressionCandidate candidate, int width, int height, int mipCount, out string mismatch)
        {
            TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
            TextureImporterPlatformSettings android = importer?.GetPlatformTextureSettings(AndroidPlatform);
            Texture texture = TextureFaces.Load(path);
            List<string> problems = new List<string>();
            if (android == null || !android.overridden || android.format != candidate.Format.ImporterFormat)
            {
                problems.Add(Loc.T("Android の設定が適用した値になっていない", "the Android settings do not have the applied values"));
            }

            if (texture == null)
            {
                problems.Add(Loc.T("テクスチャを読み込めない", "cannot load the texture"));
            }
            else
            {
                TextureFormat effectiveFormat = TextureFaces.GetFormat(texture);
                bool isFormat = AstcBlockFormat.TryFromTextureFormat(effectiveFormat, out AstcBlockFormat format) && format.Equals(candidate.Format);
                if (!isFormat)
                {
                    problems.Add(Loc.T($"実効の形式が {effectiveFormat}", $"the effective format is {effectiveFormat}"));
                }

                if (texture.width != width || texture.height != height || texture.mipmapCount != mipCount)
                {
                    problems.Add(Loc.T(
                        $"寸法・mip 数が変わった（{width}x{height}・{mipCount} → {texture.width}x{texture.height}・{texture.mipmapCount}）",
                        $"the size or mip count changed ({width}x{height}, {mipCount} -> {texture.width}x{texture.height}, {texture.mipmapCount})"));
                }
            }

            mismatch = string.Join(Loc.T("、", ", "), problems);
            return problems.Count == 0;
        }

        private string TryRestoreAfterFailure(string guid, string path, ApplyManifest manifest)
        {
            if (!TryRestoreSettings(path, manifest, out string error))
            {
                return Loc.T(
                    $" 元に戻すことにも失敗しました（{error}）。記録が残っているので、後で「元に戻す」を試してください。",
                    $" Reverting also failed ({error}). The record is kept, so try \"Revert\" later.");
            }

            _store.Delete(guid);
            return Loc.T(" 元の設定に戻しました。", " Reverted to the original settings.");
        }

        /// <summary>記録した元の Android 設定をそのまま設定し直す（元のエントリが無かった場合だけ Clear）。</summary>
        private static bool TryRestoreSettings(string path, ApplyManifest manifest, out string error)
        {
            try
            {
                TextureImporter importer = AssetImporter.GetAtPath(path) as TextureImporter;
                if (importer == null)
                {
                    error = Loc.T("テクスチャの Import 設定を読めない", "cannot read the texture's Import settings");
                    return false;
                }

                if (manifest.hadAndroidEntry)
                {
                    // Clear するとエントリごと消えて .meta のテキストが元に戻らないため、元の値（override の有無を含む）を設定し直す。
                    TextureImporterPlatformSettings original = new TextureImporterPlatformSettings();
                    JsonUtility.FromJsonOverwrite(manifest.originalAndroidJson, original);
                    importer.SetPlatformTextureSettings(original);
                }
                else
                {
                    importer.ClearPlatformTextureSettings(AndroidPlatform);
                }

                importer.SaveAndReimport();
                error = null;
                return true;
            }
            catch (Exception exception)
            {
                error = exception.Message;
                return false;
            }
        }

        private static bool HasAndroidEntry(TextureImporter importer)
        {
            Dictionary<string, string> values = ImporterSettingsComparer.Collect(importer);
            return values.Any(pair => pair.Key.EndsWith(".m_BuildTarget", StringComparison.Ordinal) && pair.Value == AndroidPlatform);
        }

        private static ApplyReport Skip(string guid, string path, string reason)
        {
            return new ApplyReport(guid, path, ApplyOutcome.Skipped, reason);
        }
    }
}
