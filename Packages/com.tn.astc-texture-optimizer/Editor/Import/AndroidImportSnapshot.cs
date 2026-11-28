using System;
using UnityEditor;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 元テクスチャの Import Settings と Android 向け実効設定のスナップショット（仕様第5.2節）。
    /// 元 Importer は読み取るだけで変更しない。
    /// </summary>
    public sealed class AndroidImportSnapshot
    {
        public const string AndroidPlatformName = "Android";

        private readonly TextureImporterSettings _textureSettings;
        private readonly TextureImporterPlatformSettings _defaultPlatformSettings;
        private readonly TextureImporterPlatformSettings _androidPlatformSettings;

        private AndroidImportSnapshot(
            string guid,
            string assetPath,
            TextureImporterSettings textureSettings,
            TextureImporterPlatformSettings defaultPlatformSettings,
            TextureImporterPlatformSettings androidPlatformSettings,
            TextureImporterFormat automaticFormat)
        {
            Guid = guid;
            AssetPath = assetPath;
            _textureSettings = textureSettings;
            _defaultPlatformSettings = defaultPlatformSettings;
            _androidPlatformSettings = androidPlatformSettings;
            AutomaticFormat = automaticFormat;
        }

        public string Guid { get; }

        public string AssetPath { get; }

        public bool HasAndroidOverride => _androidPlatformSettings.overridden;

        /// <summary>GetAutomaticFormat("Android") の値（override の有無に関わらず記録）。</summary>
        public TextureImporterFormat AutomaticFormat { get; }

        /// <summary>
        /// Android の実効形式。override が無い、または override の format が Automatic の場合は GetAutomaticFormat の値。
        /// 最終的な正否は実インポート結果の Texture2D.format で裏付ける。
        /// </summary>
        public TextureImporterFormat EffectiveFormat
        {
            get
            {
                bool usesOverrideFormat = HasAndroidOverride && _androidPlatformSettings.format != TextureImporterFormat.Automatic;
                return usesOverrideFormat ? _androidPlatformSettings.format : AutomaticFormat;
            }
        }

        /// <summary>Android の実効 Compressor Quality（override 無しなら既定プラットフォーム設定の値）。</summary>
        public int EffectiveCompressionQuality => EffectivePlatformSettings.compressionQuality;

        public int EffectiveMaxTextureSize => EffectivePlatformSettings.maxTextureSize;

        public TextureResizeAlgorithm EffectiveResizeAlgorithm => EffectivePlatformSettings.resizeAlgorithm;

        public TextureImporterType TextureType => _textureSettings.textureType;

        public bool IsSrgb => _textureSettings.sRGBTexture;

        public bool IsMipmapEnabled => _textureSettings.mipmapEnabled;

        public TextureImporterShape TextureShape => _textureSettings.textureShape;

        private TextureImporterPlatformSettings EffectivePlatformSettings => HasAndroidOverride ? _androidPlatformSettings : _defaultPlatformSettings;

        public static AndroidImportSnapshot Capture(string guid)
        {
            ScopeCheckResult scope = TextureTargetScope.ResolveGuid(guid);
            if (!scope.IsInScope)
            {
                throw new InvalidOperationException(Loc.T($"対象範囲外のアセットです: {scope.Path} ({scope.Describe()})", $"The asset is out of scope: {scope.Path} ({scope.Describe()})"));
            }

            TextureImporter importer = AssetImporter.GetAtPath(scope.Path) as TextureImporter;
            if (importer == null)
            {
                throw new InvalidOperationException(Loc.T($"TextureImporter を持たないアセットです: {scope.Path}", $"The asset has no TextureImporter: {scope.Path}"));
            }

            TextureImporterSettings textureSettings = new TextureImporterSettings();
            importer.ReadTextureSettings(textureSettings);

            TextureImporterPlatformSettings defaultSettings = CopyPlatformSettings(importer.GetDefaultPlatformTextureSettings());
            TextureImporterPlatformSettings androidSettings = CopyPlatformSettings(importer.GetPlatformTextureSettings(AndroidPlatformName));

            return new AndroidImportSnapshot(
                guid,
                scope.Path,
                textureSettings,
                defaultSettings,
                androidSettings,
                importer.GetAutomaticFormat(AndroidPlatformName));
        }

        /// <summary>TextureImporterSettings の独立したコピー。</summary>
        public TextureImporterSettings CopyTextureSettings()
        {
            TextureImporterSettings copy = new TextureImporterSettings();
            _textureSettings.CopyTo(copy);
            return copy;
        }

        public TextureImporterPlatformSettings CopyDefaultPlatformSettings()
        {
            return CopyPlatformSettings(_defaultPlatformSettings);
        }

        public TextureImporterPlatformSettings CopyAndroidPlatformSettings()
        {
            return CopyPlatformSettings(_androidPlatformSettings);
        }

        /// <summary>
        /// 候補用の Android override の土台。既存 override があればそれを、無ければ既定設定を Android 名でコピーする。
        /// maxTextureSize / resizeAlgorithm 等は現在の実効値を引き継ぐ。
        /// </summary>
        public TextureImporterPlatformSettings CreateAndroidOverrideBase()
        {
            TextureImporterPlatformSettings source = HasAndroidOverride ? _androidPlatformSettings : _defaultPlatformSettings;
            TextureImporterPlatformSettings result = CopyPlatformSettings(source);
            result.name = AndroidPlatformName;
            result.overridden = true;
            return result;
        }

        private static TextureImporterPlatformSettings CopyPlatformSettings(TextureImporterPlatformSettings source)
        {
            TextureImporterPlatformSettings copy = new TextureImporterPlatformSettings();
            source.CopyTo(copy);
            return copy;
        }
    }
}
