using System.Collections.Generic;
using System.Linq;
using System.Text;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Profile;
using UnityEngine;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 解析を開始してよい Android 環境かの確認結果（仕様第5.2節）。設定は一切変更しない。
    /// </summary>
    public sealed class AndroidEnvironmentReport
    {
        public AndroidEnvironmentReport(
            string unityVersion,
            BuildTarget activeBuildTarget,
            bool isAndroidModuleInstalled,
            MobileTextureSubtarget androidSubtarget,
            OverrideTextureCompression overrideTextureCompression,
            string activeBuildProfileName,
            ColorSpace colorSpace,
            NormalMapEncoding androidNormalMapEncoding,
            string androidTextureCompressionFormats,
            IReadOnlyList<LocText> problems)
        {
            UnityVersion = unityVersion;
            ActiveBuildTarget = activeBuildTarget;
            IsAndroidModuleInstalled = isAndroidModuleInstalled;
            AndroidSubtarget = androidSubtarget;
            OverrideTextureCompression = overrideTextureCompression;
            ActiveBuildProfileName = activeBuildProfileName;
            ColorSpace = colorSpace;
            AndroidNormalMapEncoding = androidNormalMapEncoding;
            AndroidTextureCompressionFormats = androidTextureCompressionFormats;
            ProblemTexts = problems;
        }

        public bool CanAnalyze => ProblemTexts.Count == 0;

        public string UnityVersion { get; }

        public BuildTarget ActiveBuildTarget { get; }

        public bool IsAndroidModuleInstalled { get; }

        public MobileTextureSubtarget AndroidSubtarget { get; }

        public OverrideTextureCompression OverrideTextureCompression { get; }

        /// <summary>有効な Build Profile 名。プラットフォーム既定のときは null。</summary>
        public string ActiveBuildProfileName { get; }

        public ColorSpace ColorSpace { get; }

        public NormalMapEncoding AndroidNormalMapEncoding { get; }

        public string AndroidTextureCompressionFormats { get; }

        /// <summary>解析を拒否する理由（空なら解析可能）。解析の結果の理由に残すときはこちらを使う。</summary>
        public IReadOnlyList<LocText> ProblemTexts { get; }

        /// <summary>解析を拒否する理由の、今の言語の文字列（その場で表示する用）。</summary>
        public IReadOnlyList<string> Problems => ProblemTexts.Select(problem => problem.ToString()).ToList();

        public string Describe()
        {
            StringBuilder builder = new StringBuilder();
            builder.AppendLine($"Unity: {UnityVersion}");
            builder.AppendLine($"Active build target: {ActiveBuildTarget}");
            builder.AppendLine($"Android module installed: {IsAndroidModuleInstalled}");
            builder.AppendLine($"Android subtarget: {AndroidSubtarget}");
            builder.AppendLine($"Override texture compression: {OverrideTextureCompression}");
            builder.AppendLine($"Active build profile: {ActiveBuildProfileName ?? "(platform default)"}");
            builder.AppendLine($"Color space: {ColorSpace}");
            builder.AppendLine($"Android normal map encoding: {AndroidNormalMapEncoding}");
            builder.AppendLine($"Android texture compression formats: {AndroidTextureCompressionFormats}");
            foreach (string problem in Problems)
            {
                builder.AppendLine(Loc.T($"問題: {problem}", $"Problem: {problem}"));
            }

            return builder.ToString();
        }
    }

    public static class AndroidEnvironmentValidator
    {
        public static AndroidEnvironmentReport Validate()
        {
            List<LocText> problems = new List<LocText>();

            BuildTarget activeTarget = EditorUserBuildSettings.activeBuildTarget;
            if (activeTarget != BuildTarget.Android)
            {
                // Android 以外の Editor の Texture2D.format を Android 形式とみなさない（第5.2節）。
                problems.Add(Loc.Text(
                    $"Active build target が Android ではありません（現在: {activeTarget}）。プラットフォームの切替はユーザーが行ってください。",
                    $"Active build target is not Android (current: {activeTarget}). Please switch the platform yourself."));
            }

            bool isModuleInstalled = BuildPipeline.IsBuildTargetSupported(BuildTargetGroup.Android, BuildTarget.Android);
            if (!isModuleInstalled)
            {
                problems.Add(Loc.Text("Android Build Support がインストールされていません。", "Android Build Support is not installed."));
            }

            OverrideTextureCompression overrideCompression = EditorUserBuildSettings.overrideTextureCompression;
            if (overrideCompression != OverrideTextureCompression.NoOverride)
            {
                // ForceFastCompressor / ForceUncompressed 等が有効な場合は解析を拒否し、勝手に解除しない。
                problems.Add(Loc.Text(
                    $"テクスチャ圧縮が一括で上書きされています（{overrideCompression}）。実際のビルドと違う圧縮で測ることになるため、解析できません。"
                    + "Build Profiles ウィンドウ（File > Build Profiles）の「Asset Import Overrides」にある「Texture Compression」を「No Override」に戻してください。",
                    $"Texture compression is overridden for all textures ({overrideCompression}). Analysis would measure a compression different from the actual build, so it cannot run. "
                    + "Set \"Texture Compression\" under \"Asset Import Overrides\" in the Build Profiles window (File > Build Profiles) back to \"No Override\"."));
            }

            BuildProfile activeProfile = BuildProfile.GetActiveBuildProfile();
            string profileName = activeProfile != null ? activeProfile.name : null;

            return new AndroidEnvironmentReport(
                Application.unityVersion,
                activeTarget,
                isModuleInstalled,
                EditorUserBuildSettings.androidBuildSubtarget,
                overrideCompression,
                profileName,
                PlayerSettings.colorSpace,
                PlayerSettings.GetNormalMapEncoding(NamedBuildTarget.Android),
                DescribeTextureCompressionFormats(),
                problems);
        }

        private static string DescribeTextureCompressionFormats()
        {
            TextureCompressionFormat[] formats = PlayerSettings.Android.textureCompressionFormats;
            if (formats == null || formats.Length == 0)
            {
                return "(none)";
            }

            return string.Join(", ", formats);
        }
    }
}
