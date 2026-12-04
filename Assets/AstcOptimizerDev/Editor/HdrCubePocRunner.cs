using System;
using System.Collections.Generic;
using System.IO;
using System.Security.Cryptography;
using System.Text;
using AstcTextureOptimizer.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using Object = UnityEngine.Object;

namespace AstcOptimizerDev
{
    /// <summary>
    /// スカイボックス（Cube）と ASTC HDR に対応できるかを確かめる（開発用。パッケージには入れない）。
    /// 素材はコードで作る。結果は <see cref="OutputFolder"/> のファイルに書き、そのパスを返す。
    /// </summary>
    public static class HdrCubePocRunner
    {
        public const string SourceFolder = "Assets/AstcOptimizerDev/HdrCubePoc";
        public const string OutputFolder = "Library/ASTCTextureOptimizer/PoC/hdr_cube";

        public const string CubePngPath = SourceFolder + "/Cube_LatLong_512x256.png";
        public const string CubeCopyPath = SourceFolder + "/Cube_LatLong_Copy.png";
        public const string HdrPath = SourceFolder + "/Hdr_512x256.exr";
        public const string HdrCubePath = SourceFolder + "/HdrCube_LatLong_512x256.exr";

        private const string AndroidName = "Android";
        private const int ImageWidth = 512;
        private const int ImageHeight = 256;

        private static readonly CubemapFace[] Faces =
        {
            CubemapFace.PositiveX, CubemapFace.NegativeX, CubemapFace.PositiveY,
            CubemapFace.NegativeY, CubemapFace.PositiveZ, CubemapFace.NegativeZ,
        };

        /// <summary>素材を作る（Cube の PNG、2D の .exr、Cube の .exr）。</summary>
        public static string Prepare()
        {
            Directory.CreateDirectory(SourceFolder);
            WriteImage(CubePngPath, false);
            WriteImage(HdrPath, true);
            WriteImage(HdrCubePath, true);
            AssetDatabase.Refresh(ImportAssetOptions.ForceSynchronousImport);
            SetShape(CubePngPath, TextureImporterShape.TextureCube);
            SetShape(HdrCubePath, TextureImporterShape.TextureCube);
            return "prepared";
        }

        /// <summary>確認 1: Cube の検索・型・面ごとの生データと画素・今の GPU の復号。</summary>
        public static string CubeProbe()
        {
            StringBuilder log = new StringBuilder();
            log.AppendLine("t:Texture2D => " + string.Join(", ", FindPaths("t:Texture2D")));
            log.AppendLine("t:Cubemap   => " + string.Join(", ", FindPaths("t:Cubemap")));
            log.AppendLine("t:Texture   => " + string.Join(", ", FindPaths("t:Texture")));
            log.AppendLine("mainType(cube png) = " + AssetDatabase.GetMainAssetTypeAtPath(CubePngPath));

            Reimport(CubePngPath, TextureImporterFormat.RGBA32);
            log.AppendLine("Load<Texture2D> is null = " + (AssetDatabase.LoadAssetAtPath<Texture2D>(CubePngPath) == null));
            Cubemap reference = AssetDatabase.LoadAssetAtPath<Cubemap>(CubePngPath);
            log.AppendLine($"reference format={reference.format} face={reference.width}x{reference.height} mips={reference.mipmapCount} readable={reference.isReadable}");
            byte[][] referenceFaces = new byte[Faces.Length][];
            for (int face = 0; face < Faces.Length; face++)
            {
                referenceFaces[face] = reference.GetPixelData<byte>(0, Faces[face]).ToArray();
            }

            int size = reference.width;
            log.AppendLine($"reference face bytes={referenceFaces[0].Length} expected={size * size * 4}");

            Reimport(CubePngPath, TextureImporterFormat.ASTC_6x6);
            Cubemap compressed = AssetDatabase.LoadAssetAtPath<Cubemap>(CubePngPath);
            bool isSrgb = GraphicsFormatUtility.IsSRGBFormat(compressed.graphicsFormat);
            log.AppendLine($"compressed format={compressed.format} graphicsFormat={compressed.graphicsFormat} srgb={isSrgb} mips={compressed.mipmapCount}");
            long total = 0;
            long expectedTotal = 0;
            for (int mip = 0; mip < compressed.mipmapCount; mip++)
            {
                int mipSize = Math.Max(1, size >> mip);
                long blocks = (long)Math.Ceiling(mipSize / 6.0) * (long)Math.Ceiling(mipSize / 6.0);
                foreach (CubemapFace face in Faces)
                {
                    total += compressed.GetPixelData<byte>(mip, face).Length;
                    expectedTotal += blocks * 16;
                }
            }

            log.AppendLine($"compressed total bytes={total} expected(6 faces)={expectedTotal}");
            for (int face = 0; face < Faces.Length; face++)
            {
                byte[] raw = compressed.GetPixelData<byte>(0, Faces[face]).ToArray();
                DecodedMip decoded = TextureDecodeBackend.DecodeRawMip(raw, size, size, compressed.format, isSrgb);
                StringBuilder row = new StringBuilder($"face {Faces[face]}: psnr vs reference faces =");
                for (int other = 0; other < Faces.Length; other++)
                {
                    row.Append($" {Psnr(decoded.Rgba32, referenceFaces[other]):F1}");
                }

                row.Append($" | flippedY={Psnr(decoded.Rgba32, FlipRows(referenceFaces[face], size, size)):F1}");
                log.AppendLine(row.ToString());
            }

            return Save("cube", log);
        }

        /// <summary>確認 2: 設定を写した作業コピーが、元と同じ結果（生データ）になるか。</summary>
        public static string CubeCopyProbe()
        {
            StringBuilder log = new StringBuilder();
            TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(CubePngPath);
            TextureImporterSettings settings = new TextureImporterSettings();
            importer.ReadTextureSettings(settings);
            settings.textureShape = TextureImporterShape.TextureCube;
            settings.generateCubemap = TextureImporterGenerateCubemap.Cylindrical;
            settings.seamlessCubemap = true;
            settings.cubemapConvolution = TextureImporterCubemapConvolution.Specular;
            importer.SetTextureSettings(settings);
            SetAndroid(importer, TextureImporterFormat.ASTC_6x6);
            importer.isReadable = true;
            importer.SaveAndReimport();
            Cubemap source = AssetDatabase.LoadAssetAtPath<Cubemap>(CubePngPath);
            string sourceHash = HashCubemap(source);
            log.AppendLine($"source format={source.format} face={source.width} mips={source.mipmapCount} hash={sourceHash}");

            AndroidImportSnapshot snapshot = AndroidImportSnapshot.Capture(AssetDatabase.AssetPathToGUID(CubePngPath));
            log.AppendLine($"snapshot shape={snapshot.TextureShape} effectiveFormat={snapshot.EffectiveFormat} automatic={snapshot.AutomaticFormat}");

            File.Copy(CubePngPath, CubeCopyPath, true);
            AssetDatabase.ImportAsset(CubeCopyPath, ImportAssetOptions.ForceSynchronousImport);
            log.AppendLine("copy mainType before settings = " + AssetDatabase.GetMainAssetTypeAtPath(CubeCopyPath));
            TextureImporter copyImporter = (TextureImporter)AssetImporter.GetAtPath(CubeCopyPath);
            copyImporter.SetTextureSettings(snapshot.CopyTextureSettings());
            copyImporter.SetPlatformTextureSettings(snapshot.CopyDefaultPlatformSettings());
            copyImporter.SetPlatformTextureSettings(snapshot.CopyAndroidPlatformSettings());
            copyImporter.isReadable = true;
            copyImporter.SaveAndReimport();
            log.AppendLine("copy mainType after settings = " + AssetDatabase.GetMainAssetTypeAtPath(CubeCopyPath));
            Cubemap copy = AssetDatabase.LoadAssetAtPath<Cubemap>(CubeCopyPath);
            string copyHash = copy != null ? HashCubemap(copy) : "(null)";
            log.AppendLine($"copy hash={copyHash} same={copyHash == sourceHash}");

            // 形を 2D に戻してから Cube にしても読めるか（作業コピーの使い回しで、2D と Cube が混ざる場合）
            TextureImporterSettings flat = snapshot.CopyTextureSettings();
            flat.textureShape = TextureImporterShape.Texture2D;
            copyImporter.SetTextureSettings(flat);
            copyImporter.SaveAndReimport();
            log.AppendLine("copy mainType as 2D = " + AssetDatabase.GetMainAssetTypeAtPath(CubeCopyPath));
            copyImporter.SetTextureSettings(snapshot.CopyTextureSettings());
            copyImporter.SaveAndReimport();
            Cubemap again = AssetDatabase.LoadAssetAtPath<Cubemap>(CubeCopyPath);
            string againHash = again != null ? HashCubemap(again) : "(null)";
            log.AppendLine($"copy back to Cube hash same={againHash == sourceHash}");
            return Save("cube_copy", log);
        }

        /// <summary>確認 3 と 4: .exr の自動の形式、浮動小数点の参照、ASTC HDR の復号。</summary>
        public static string HdrProbe()
        {
            StringBuilder log = new StringBuilder();
            float[] original = CreatePixels(true);
            log.AppendLine($"original max={Max(original):F3}");

            TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(HdrPath);
            importer.ClearPlatformTextureSettings(AndroidName);
            importer.isReadable = true;
            importer.SaveAndReimport();
            Texture2D automatic = AssetDatabase.LoadAssetAtPath<Texture2D>(HdrPath);
            log.AppendLine($"automatic: GetAutomaticFormat(Android)={importer.GetAutomaticFormat(AndroidName)} texture.format={automatic.format} graphicsFormat={automatic.graphicsFormat} sRGBTexture={importer.sRGBTexture} type={importer.textureType} hasAlpha={importer.DoesSourceTextureHaveAlpha()} buildTarget={EditorUserBuildSettings.activeBuildTarget}");
            log.AppendLine($"ASTC HDR sample support: {SystemInfo.IsFormatSupported(GraphicsFormat.RGBA_ASTC6X6_UFloat, GraphicsFormatUsage.Sample)} device={SystemInfo.graphicsDeviceType}");

            float[] reference = null;
            foreach (TextureImporterFormat format in new[] { TextureImporterFormat.RGBAHalf, TextureImporterFormat.RGBAFloat })
            {
                try
                {
                    Reimport(HdrPath, format);
                    Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(HdrPath);
                    float[] pixels = ToFloats(texture.GetPixels(0));
                    log.AppendLine($"{format}: texture.format={texture.format} max={Max(pixels):F3} {Compare(pixels, original)} (vs original)");
                    if (texture.format == TextureFormat.RGBAFloat)
                    {
                        float[] direct = texture.GetPixelData<float>(0).ToArray();
                        log.AppendLine($"  GetPixelData<float> {Compare(direct, pixels)} (vs GetPixels)");
                    }

                    reference = reference ?? pixels;
                }
                catch (Exception exception)
                {
                    log.AppendLine($"{format}: FAILED {exception.GetType().Name} {exception.Message}");
                }
            }

            TextureImporterFormat[] hdrFormats =
            {
                TextureImporterFormat.ASTC_HDR_4x4, TextureImporterFormat.ASTC_HDR_6x6,
                TextureImporterFormat.ASTC_HDR_8x8, TextureImporterFormat.ASTC_HDR_12x12,
            };
            foreach (TextureImporterFormat format in hdrFormats)
            {
                try
                {
                    Reimport(HdrPath, format);
                    Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(HdrPath);
                    byte[] raw = texture.GetPixelData<byte>(0).ToArray();
                    log.AppendLine($"{format}: texture.format={texture.format} graphicsFormat={texture.graphicsFormat} mip0 bytes={raw.Length} mips={texture.mipmapCount}");
                    float[] blit = DecodeFloat(raw, texture.width, texture.height, texture.format);
                    log.AppendLine($"  blit(float RT): max={Max(blit):F3} {Compare(blit, reference)}");
                    try
                    {
                        float[] cpu = ToFloats(texture.GetPixels(0));
                        log.AppendLine($"  GetPixels:      max={Max(cpu):F3} {Compare(cpu, reference)} | vs blit {Compare(cpu, blit)}");
                    }
                    catch (Exception exception)
                    {
                        log.AppendLine($"  GetPixels: FAILED {exception.GetType().Name} {exception.Message}");
                    }
                }
                catch (Exception exception)
                {
                    log.AppendLine($"{format}: FAILED {exception.GetType().Name} {exception.Message}");
                }
            }

            try
            {
                Reimport(HdrPath, TextureImporterFormat.ASTC_6x6);
                Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(HdrPath);
                byte[] raw = texture.GetPixelData<byte>(0).ToArray();
                float[] blit = DecodeFloat(raw, texture.width, texture.height, texture.format);
                log.AppendLine($"ASTC_6x6 (LDR) on exr: texture.format={texture.format} graphicsFormat={texture.graphicsFormat} max={Max(blit):F3} {Compare(blit, reference)}");
            }
            catch (Exception exception)
            {
                log.AppendLine($"ASTC_6x6 (LDR) on exr: FAILED {exception.GetType().Name} {exception.Message}");
            }

            return Save("hdr", log);
        }

        /// <summary>確認 3 と 4 の Cube 版: HDR の Cube を面ごとに読み、ASTC HDR を復号する。</summary>
        public static string HdrCubeProbe()
        {
            StringBuilder log = new StringBuilder();
            TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(HdrCubePath);
            importer.ClearPlatformTextureSettings(AndroidName);
            importer.isReadable = true;
            importer.SaveAndReimport();
            Cubemap automatic = AssetDatabase.LoadAssetAtPath<Cubemap>(HdrCubePath);
            log.AppendLine($"automatic: GetAutomaticFormat(Android)={importer.GetAutomaticFormat(AndroidName)} format={automatic.format} graphicsFormat={automatic.graphicsFormat} face={automatic.width} mips={automatic.mipmapCount}");

            Reimport(HdrCubePath, TextureImporterFormat.RGBAHalf);
            Cubemap reference = AssetDatabase.LoadAssetAtPath<Cubemap>(HdrCubePath);
            int size = reference.width;
            float[][] referenceFaces = new float[Faces.Length][];
            for (int face = 0; face < Faces.Length; face++)
            {
                referenceFaces[face] = ToFloats(reference.GetPixels(Faces[face], 0));
            }

            log.AppendLine($"reference format={reference.format} face={size} max(+Y)={Max(referenceFaces[2]):F3} max(-Y)={Max(referenceFaces[3]):F3}");
            byte[] rawHalf = reference.GetPixelData<byte>(0, CubemapFace.PositiveY).ToArray();
            float[] halfBlit = DecodeFloat(rawHalf, size, size, reference.format);
            log.AppendLine($"reference +Y: blit(raw half) vs GetPixels {Compare(halfBlit, referenceFaces[2])}");

            Reimport(HdrCubePath, TextureImporterFormat.ASTC_HDR_6x6);
            Cubemap compressed = AssetDatabase.LoadAssetAtPath<Cubemap>(HdrCubePath);
            log.AppendLine($"compressed format={compressed.format} graphicsFormat={compressed.graphicsFormat} mips={compressed.mipmapCount}");
            for (int face = 0; face < Faces.Length; face++)
            {
                byte[] raw = compressed.GetPixelData<byte>(0, Faces[face]).ToArray();
                float[] decoded = DecodeFloat(raw, size, size, compressed.format);
                log.AppendLine($"face {Faces[face]}: bytes={raw.Length} max={Max(decoded):F3} {Compare(decoded, referenceFaces[face])} | flippedY {Compare(decoded, FlipRows(referenceFaces[face], size, size))}");
            }

            return Save("hdr_cube", log);
        }

        /// <summary>
        /// 確認 3 の補足: .exr を LDR の形式（RGBA32、ASTC_6x6）でインポートした結果が、
        /// 元の値を 0〜1 に切り詰めて sRGB にしたものと同じか（RGBM などの別の符号化になっていないか）。
        /// </summary>
        public static string LdrOnExrProbe()
        {
            StringBuilder log = new StringBuilder();
            float[] original = CreatePixels(true);
            DecodedMip clamped = Expose(original, ImageWidth, ImageHeight, 1f, out double clippedRate, out _);
            log.AppendLine($"clipped pixels in original = {clippedRate * 100:F1}%");

            Reimport(HdrPath, TextureImporterFormat.RGBA32);
            Texture2D reference = AssetDatabase.LoadAssetAtPath<Texture2D>(HdrPath);
            byte[] referenceBytes = reference.GetPixelData<byte>(0).ToArray();
            log.AppendLine($"2D RGBA32: format={reference.format} graphicsFormat={reference.graphicsFormat} psnr vs clamp+sRGB(original)={Psnr(referenceBytes, clamped.Rgba32):F1}");

            Reimport(HdrPath, TextureImporterFormat.ASTC_6x6);
            Texture2D compressed = AssetDatabase.LoadAssetAtPath<Texture2D>(HdrPath);
            bool isSrgb = GraphicsFormatUtility.IsSRGBFormat(compressed.graphicsFormat);
            DecodedMip decoded = TextureDecodeBackend.DecodeMipViaGpu(compressed, 0);
            log.AppendLine($"2D ASTC_6x6: graphicsFormat={compressed.graphicsFormat} srgb={isSrgb} psnr vs RGBA32 reference={Psnr(decoded.Rgba32, referenceBytes):F1}");

            Reimport(HdrCubePath, TextureImporterFormat.RGBA32);
            Cubemap cubeReference = AssetDatabase.LoadAssetAtPath<Cubemap>(HdrCubePath);
            int size = cubeReference.width;
            byte[][] faces = new byte[Faces.Length][];
            for (int face = 0; face < Faces.Length; face++)
            {
                faces[face] = cubeReference.GetPixelData<byte>(0, Faces[face]).ToArray();
            }

            log.AppendLine($"Cube RGBA32: format={cubeReference.format} graphicsFormat={cubeReference.graphicsFormat}");
            Reimport(HdrCubePath, TextureImporterFormat.ASTC_6x6);
            Cubemap cubeCompressed = AssetDatabase.LoadAssetAtPath<Cubemap>(HdrCubePath);
            bool isCubeSrgb = GraphicsFormatUtility.IsSRGBFormat(cubeCompressed.graphicsFormat);
            for (int face = 0; face < Faces.Length; face++)
            {
                byte[] raw = cubeCompressed.GetPixelData<byte>(0, Faces[face]).ToArray();
                DecodedMip faceDecoded = TextureDecodeBackend.DecodeRawMip(raw, size, size, cubeCompressed.format, isCubeSrgb);
                log.AppendLine($"Cube ASTC_6x6 face {Faces[face]}: psnr vs RGBA32 reference={Psnr(faceDecoded.Rgba32, faces[face]):F1}");
            }

            return Save("ldr_on_exr", log);
        }

        /// <summary>
        /// 確認 5: 露出を 1 段ずつ変えて 8 ビットの sRGB にし、今の色の指標で測る。
        /// 形式ごとに、露出ごとの SSIM・ΔE と、白飛び・黒つぶれの画素の割合を書く。
        /// </summary>
        public static string ExposureProbe(string path, int minimumEv, int maximumEv)
        {
            StringBuilder log = new StringBuilder();
            Reimport(path, TextureImporterFormat.RGBAHalf);
            Texture2D referenceTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            int width = referenceTexture.width;
            int height = referenceTexture.height;
            float[] reference = ToFloats(referenceTexture.GetPixels(0));
            float[] luminance = new float[width * height];
            for (int i = 0; i < luminance.Length; i++)
            {
                luminance[i] = (0.2126f * reference[i * 4]) + (0.7152f * reference[(i * 4) + 1]) + (0.0722f * reference[(i * 4) + 2]);
            }

            Array.Sort(luminance);
            log.AppendLine($"{Path.GetFileName(path)} {width}x{height} luminance p1={Percentile(luminance, 0.01):G4} p10={Percentile(luminance, 0.10):G4} p50={Percentile(luminance, 0.50):G4} p90={Percentile(luminance, 0.90):G4} p99={Percentile(luminance, 0.99):G4} p99.9={Percentile(luminance, 0.999):G4} max={luminance[luminance.Length - 1]:G4}");
            log.AppendLine($"EV that maps p50 to 0.18 = {Math.Log(0.18 / Math.Max(1e-6, Percentile(luminance, 0.50)), 2):F2}, p99 to 1.0 = {Math.Log(1.0 / Math.Max(1e-6, Percentile(luminance, 0.99)), 2):F2}, p10 to 0.18 = {Math.Log(0.18 / Math.Max(1e-6, Percentile(luminance, 0.10)), 2):F2}");

            MetricsParameters parameters = new MetricsParameters();
            TextureImporterFormat[] formats =
            {
                TextureImporterFormat.ASTC_HDR_4x4, TextureImporterFormat.ASTC_HDR_6x6,
                TextureImporterFormat.ASTC_HDR_8x8, TextureImporterFormat.ASTC_HDR_12x12,
            };
            foreach (TextureImporterFormat format in formats)
            {
                Reimport(path, format);
                Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                float[] decoded = DecodeFloat(texture.GetPixelData<byte>(0).ToArray(), width, height, texture.format);
                log.AppendLine($"== {format}");
                log.AppendLine("EV\tclipped%\tblack%\tSSIM\ttileSSIM\tmeanDE\tp99DE\tmaxTileDE");
                for (int ev = minimumEv; ev <= maximumEv; ev++)
                {
                    float scale = Mathf.Pow(2f, ev);
                    DecodedMip referenceMip = Expose(reference, width, height, scale, out double clipped, out double black);
                    DecodedMip decodedMip = Expose(decoded, width, height, scale, out _, out _);
                    MipColorMetrics metrics = ColorMetrics.Evaluate(
                        PreparedColorImage.FromOpaque(referenceMip), PreparedColorImage.FromOpaque(decodedMip), 0, parameters);
                    log.AppendLine($"{ev}\t{clipped * 100:F1}\t{black * 100:F1}\t{metrics.Ssim:F4}\t{metrics.MinTileSsim:F4}\t{metrics.MeanDeltaE:F3}\t{metrics.P99DeltaE:F3}\t{metrics.MaxTileMeanDeltaE:F3}");
                }
            }

            return Save("exposure_" + Path.GetFileNameWithoutExtension(path), log);
        }

        /// <summary>
        /// 段階 3 の準備: 実物の HDR の素材で、HDR の持ち方（RGBM の RGBA32 / RGBM の ASTC / ASTC HDR）ごとに、
        /// 露出を 1 段ずつ変えた指標を書く。露出の範囲の案は「輝度の 99% 点が 1 になる露出」から
        /// 「10% 点が 0.18 になる露出」まで（行の先頭に * を付ける）。範囲の中の最悪値と、標準の基準での合否も書く。
        /// </summary>
        public static string ExposureSummary(string path)
        {
            StringBuilder log = new StringBuilder();
            Reimport(path, TextureImporterFormat.RGBAHalf);
            Texture2D referenceTexture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
            int width = referenceTexture.width;
            int height = referenceTexture.height;
            float[] reference = ToFloats(referenceTexture.GetPixels(0));
            float[] luminance = new float[width * height];
            for (int i = 0; i < luminance.Length; i++)
            {
                luminance[i] = (0.2126f * reference[i * 4]) + (0.7152f * reference[(i * 4) + 1]) + (0.0722f * reference[(i * 4) + 2]);
            }

            Array.Sort(luminance);
            double lowEv = Math.Log(1.0 / Math.Max(1e-6, Percentile(luminance, 0.99)), 2);
            double highEv = Math.Log(0.18 / Math.Max(1e-6, Percentile(luminance, 0.10)), 2);
            int firstEv = (int)Math.Floor(lowEv);
            int lastEv = (int)Math.Ceiling(highEv);
            log.AppendLine($"{Path.GetFileName(path)} {width}x{height} luminance p1={Percentile(luminance, 0.01):G3} p10={Percentile(luminance, 0.10):G3} p50={Percentile(luminance, 0.50):G3} p90={Percentile(luminance, 0.90):G3} p99={Percentile(luminance, 0.99):G3} p99.9={Percentile(luminance, 0.999):G3} max={luminance[luminance.Length - 1]:G4}");
            log.AppendLine($"range: EV {firstEv} .. {lastEv} (p99->1.0 = {lowEv:F2}, p10->0.18 = {highEv:F2})");

            MetricsParameters parameters = new MetricsParameters();
            QualityProfile standard = QualityProfile.CreateStandard();
            (string name, TextureImporterFormat format, bool isRgbm)[] variants =
            {
                ("RGBM RGBA32", TextureImporterFormat.RGBA32, true),
                ("RGBM ASTC_4x4", TextureImporterFormat.ASTC_4x4, true),
                ("RGBM ASTC_6x6", TextureImporterFormat.ASTC_6x6, true),
                ("RGBM ASTC_8x8", TextureImporterFormat.ASTC_8x8, true),
                ("RGBM ASTC_12x12", TextureImporterFormat.ASTC_12x12, true),
                ("ASTC_HDR_4x4", TextureImporterFormat.ASTC_HDR_4x4, false),
                ("ASTC_HDR_6x6", TextureImporterFormat.ASTC_HDR_6x6, false),
                ("ASTC_HDR_8x8", TextureImporterFormat.ASTC_HDR_8x8, false),
                ("ASTC_HDR_12x12", TextureImporterFormat.ASTC_HDR_12x12, false),
            };
            StringBuilder summary = new StringBuilder();
            foreach ((string name, TextureImporterFormat format, bool isRgbm) in variants)
            {
                Reimport(path, format);
                Texture2D texture = AssetDatabase.LoadAssetAtPath<Texture2D>(path);
                float[] decoded;
                if (isRgbm)
                {
                    byte[] stored = texture.format == TextureFormat.RGBA32
                        ? texture.GetPixelData<byte>(0).ToArray()
                        : TextureDecodeBackend.DecodeMipViaGpu(texture, 0).Rgba32;
                    decoded = DecodeRgbm(stored);
                }
                else
                {
                    decoded = DecodeFloat(texture.GetPixelData<byte>(0).ToArray(), width, height, texture.format);
                }

                log.AppendLine($"== {name} (texture.format={texture.format}, bytes mip0={texture.GetPixelData<byte>(0).Length}) vs reference: {Compare(decoded, reference)}");
                log.AppendLine("  EV\tclipped%\tblack%\tSSIM\ttileSSIM\tmeanDE\tp99DE");
                double worstSsim = 1;
                double worstTile = 1;
                double worstMean = 0;
                double worstP99 = 0;
                for (int ev = firstEv - 2; ev <= lastEv + 2; ev++)
                {
                    float scale = Mathf.Pow(2f, ev);
                    DecodedMip referenceMip = Expose(reference, width, height, scale, out double clipped, out double black);
                    DecodedMip decodedMip = Expose(decoded, width, height, scale, out _, out _);
                    MipColorMetrics metrics = ColorMetrics.Evaluate(
                        PreparedColorImage.FromOpaque(referenceMip), PreparedColorImage.FromOpaque(decodedMip), 0, parameters);
                    bool isInRange = ev >= firstEv && ev <= lastEv;
                    log.AppendLine($"{(isInRange ? "*" : " ")} {ev}\t{clipped * 100:F1}\t{black * 100:F1}\t{metrics.Ssim:F4}\t{metrics.MinTileSsim:F4}\t{metrics.MeanDeltaE:F3}\t{metrics.P99DeltaE:F3}");
                    if (isInRange)
                    {
                        worstSsim = Math.Min(worstSsim, metrics.Ssim ?? 1);
                        worstTile = Math.Min(worstTile, metrics.MinTileSsim ?? 1);
                        worstMean = Math.Max(worstMean, metrics.MeanDeltaE);
                        worstP99 = Math.Max(worstP99, metrics.P99DeltaE);
                    }
                }

                bool isPassed = worstSsim >= standard.ColorSsimMin && worstTile >= standard.ColorTileSsimMin
                    && worstMean <= standard.ColorMeanDeltaEMax && worstP99 <= standard.ColorP99DeltaEMax;
                summary.AppendLine($"{name}\tSSIM={worstSsim:F4}\ttileSSIM={worstTile:F4}\tmeanDE={worstMean:F2}\tp99DE={worstP99:F2}\t{(isPassed ? "pass" : "FAIL")}");
            }

            log.AppendLine("== worst in range (Standard: SSIM>=0.88 tileSSIM>=0.85 meanDE<=3.5 p99DE<=12)");
            log.Append(summary);
            return Save("summary_" + Path.GetFileNameWithoutExtension(path), log);
        }

        /// <summary>RGBM（色空間が Linear のときの Unity の式）を HDR の値に戻す: リニア(RGB) × 5^2.2 × A^2.2。</summary>
        public static float[] DecodeRgbm(byte[] stored)
        {
            const float Range = 34.493242f;
            float[] result = new float[stored.Length];
            for (int i = 0; i < stored.Length; i += 4)
            {
                float multiplier = Range * Mathf.Pow(stored[i + 3] / 255f, 2.2f);
                result[i] = Mathf.GammaToLinearSpace(stored[i] / 255f) * multiplier;
                result[i + 1] = Mathf.GammaToLinearSpace(stored[i + 1] / 255f) * multiplier;
                result[i + 2] = Mathf.GammaToLinearSpace(stored[i + 2] / 255f) * multiplier;
                result[i + 3] = 1f;
            }

            return result;
        }

        /// <summary>
        /// 段階 3 の確認: 実物の HDR の素材を、今の設定を RGBM の ASTC（ASTC_4x4）と ASTC HDR（ASTC_HDR_4x4）にして、
        /// ツールで解析する（標準の基準、全形式を評価）。isCube なら形を Cube にする。
        /// </summary>
        public static string AnalyzeReal(string path, bool isCube)
        {
            StringBuilder log = new StringBuilder();
            foreach (TextureImporterFormat format in new[] { TextureImporterFormat.ASTC_4x4, TextureImporterFormat.ASTC_HDR_4x4 })
            {
                TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(path);
                importer.textureShape = isCube ? TextureImporterShape.TextureCube : TextureImporterShape.Texture2D;
                SetAndroid(importer, format);
                importer.isReadable = false;
                importer.SaveAndReimport();

                TextureAnalysisSettings settings = new TextureAnalysisSettings { Profile = QualityProfile.CreateStandard() };
                settings.Search.CompareAll = true;
                OptimizationResult result = TextureAnalyzer.Analyze(AssetDatabase.AssetPathToGUID(path), settings, System.Threading.CancellationToken.None);
                string exposures = result.HdrExposures != null ? string.Join(",", result.HdrExposures) : "-";
                log.AppendLine($"== {Path.GetFileName(path)} cube={isCube} current={format}: status={result.Status} usage={result.Usage} size={result.Width}x{result.Height}x{result.FaceCount} mips={result.MipCount} bytes={result.CurrentBytes} exposures=[{exposures}] imports={result.Counters.ImportCount} time={result.ElapsedSeconds:F1}s");
                log.AppendLine($"   reason: {result.Reason}");
                if (result.BaselineMetrics?.ColorMips != null && result.BaselineMetrics.ColorMips.Count > 0)
                {
                    log.AppendLine("   Current\t" + DescribeMip(result.BaselineMetrics.ColorMips[0]));
                }

                foreach (CandidateRecord record in result.Candidates)
                {
                    string metrics = record.Metrics?.ColorMips != null && record.Metrics.ColorMips.Count > 0 ? DescribeMip(record.Metrics.ColorMips[0]) : "(no metrics)";
                    log.AppendLine($"   {record.Candidate.Format.Name}\t{record.Outcome}\t{record.PayloadBytes}\t{metrics}");
                }
            }

            return Save($"analyze_{Path.GetFileNameWithoutExtension(path)}_{(isCube ? "cube" : "2d")}", log);
        }

        private static string DescribeMip(MipColorMetrics m)
        {
            return $"SSIM={m.Ssim:F4} tileSSIM={m.MinTileSsim:F4} meanDE={m.MeanDeltaE:F2} p99DE={m.P99DeltaE:F2} worstEV={m.WorstExposure} worstTile=({m.WorstTileX},{m.WorstTileY}) {m.Width}x{m.Height}";
        }

        /// <summary>露出を掛けて 0〜1 に切り詰め、sRGB の 8 ビットにする。</summary>
        public static DecodedMip Expose(float[] linear, int width, int height, float scale, out double clippedRate, out double blackRate)
        {
            byte[] rgba = new byte[width * height * 4];
            long clipped = 0;
            long black = 0;
            for (int i = 0; i < width * height; i++)
            {
                bool isClipped = false;
                bool isBlack = true;
                for (int channel = 0; channel < 3; channel++)
                {
                    float value = linear[(i * 4) + channel] * scale;
                    isClipped |= value >= 1f;
                    byte encoded = (byte)Mathf.RoundToInt(Mathf.LinearToGammaSpace(Mathf.Clamp01(value)) * 255f);
                    isBlack &= encoded == 0;
                    rgba[(i * 4) + channel] = encoded;
                }

                rgba[(i * 4) + 3] = 255;
                clipped += isClipped ? 1 : 0;
                black += isBlack ? 1 : 0;
            }

            clippedRate = clipped / (double)(width * height);
            blackRate = black / (double)(width * height);
            return new DecodedMip(width, height, rgba);
        }

        private static float Percentile(float[] sorted, double rate)
        {
            return sorted[Math.Min(sorted.Length - 1, (int)(rate * sorted.Length))];
        }

        /// <summary>1 mip 分の生データを、浮動小数点の RenderTexture に Blit して読み戻す（RGBA、行は下から上）。</summary>
        public static float[] DecodeFloat(byte[] raw, int width, int height, TextureFormat format)
        {
            Texture2D temporary = new Texture2D(width, height, format, false, true);
            RenderTextureDescriptor descriptor = new RenderTextureDescriptor(width, height, GraphicsFormat.R32G32B32A32_SFloat, 0)
            {
                useMipMap = false,
                autoGenerateMips = false,
                msaaSamples = 1,
            };
            RenderTexture renderTexture = RenderTexture.GetTemporary(descriptor);
            RenderTexture previous = RenderTexture.active;
            Texture2D readback = new Texture2D(width, height, TextureFormat.RGBAFloat, false, true);
            try
            {
                temporary.filterMode = FilterMode.Point;
                temporary.wrapMode = TextureWrapMode.Clamp;
                temporary.LoadRawTextureData(raw);
                temporary.Apply(false, false);
                Graphics.Blit(temporary, renderTexture);
                RenderTexture.active = renderTexture;
                readback.ReadPixels(new Rect(0, 0, width, height), 0, 0, false);
                readback.Apply(false, false);
                return readback.GetPixelData<float>(0).ToArray();
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(renderTexture);
                Object.DestroyImmediate(readback);
                Object.DestroyImmediate(temporary);
            }
        }

        public static void Reimport(string path, TextureImporterFormat format)
        {
            TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(path);
            SetAndroid(importer, format);
            importer.isReadable = true;
            importer.SaveAndReimport();
        }

        private static void SetAndroid(TextureImporter importer, TextureImporterFormat format)
        {
            TextureImporterPlatformSettings android = importer.GetPlatformTextureSettings(AndroidName);
            android.overridden = true;
            android.format = format;
            android.compressionQuality = 100;
            importer.SetPlatformTextureSettings(android);
        }

        private static void SetShape(string path, TextureImporterShape shape)
        {
            TextureImporter importer = (TextureImporter)AssetImporter.GetAtPath(path);
            importer.textureShape = shape;
            importer.isReadable = true;
            importer.SaveAndReimport();
        }

        private static List<string> FindPaths(string filter)
        {
            List<string> paths = new List<string>();
            foreach (string guid in AssetDatabase.FindAssets(filter, new[] { SourceFolder }))
            {
                paths.Add(Path.GetFileName(AssetDatabase.GUIDToAssetPath(guid)));
            }

            return paths;
        }

        private static void WriteImage(string path, bool isHdr)
        {
            float[] pixels = CreatePixels(isHdr);
            Color[] colors = new Color[ImageWidth * ImageHeight];
            for (int i = 0; i < colors.Length; i++)
            {
                colors[i] = new Color(pixels[i * 4], pixels[(i * 4) + 1], pixels[(i * 4) + 2], 1f);
            }

            Texture2D texture = new Texture2D(ImageWidth, ImageHeight, isHdr ? TextureFormat.RGBAFloat : TextureFormat.RGBA32, false, isHdr);
            try
            {
                texture.SetPixels(colors);
                texture.Apply(false);
                byte[] bytes = isHdr ? texture.EncodeToEXR(Texture2D.EXRFlags.OutputAsFloat) : texture.EncodeToPNG();
                File.WriteAllBytes(path, bytes);
            }
            finally
            {
                Object.DestroyImmediate(texture);
            }
        }

        /// <summary>
        /// 経度と緯度で並べた空の画像（RGBA の float、行は下から上）。上半分が空と太陽、下半分が暗い地面。
        /// isHdr なら太陽の近くが 1 を大きく超える。LDR では 0〜1 に切り詰める。
        /// </summary>
        public static float[] CreatePixels(bool isHdr)
        {
            float[] pixels = new float[ImageWidth * ImageHeight * 4];
            for (int y = 0; y < ImageHeight; y++)
            {
                for (int x = 0; x < ImageWidth; x++)
                {
                    float u = (x + 0.5f) / ImageWidth;
                    float v = (y + 0.5f) / ImageHeight;
                    float noise = (((uint)((x * 73856093) ^ (y * 19349663)) >> 8) & 0xFF) / 255f;
                    float r;
                    float g;
                    float b;
                    if (v > 0.5f)
                    {
                        float height = (v - 0.5f) * 2f;
                        float cloud = 0.25f * (0.5f + (0.5f * Mathf.Sin(u * 40f) * Mathf.Sin(v * 60f))) + (0.05f * noise);
                        float du = (u - 0.3f) * 2f;
                        float dv = v - 0.78f;
                        float distance = (du * du) + (dv * dv);
                        float sun = (60f * Mathf.Exp(-distance / 0.0008f)) + (3f * Mathf.Exp(-distance / 0.02f));
                        r = Mathf.Lerp(0.6f, 0.1f, height) + cloud + sun;
                        g = Mathf.Lerp(0.8f, 0.25f, height) + cloud + (sun * 0.9f);
                        b = Mathf.Lerp(1.2f, 0.9f, height) + cloud + (sun * 0.7f);
                    }
                    else
                    {
                        bool isChecker = (((x / 16) + (y / 16)) & 1) == 0;
                        float ground = 0.03f + (isChecker ? 0.08f : 0f) + (0.03f * noise);
                        r = ground * 1.2f;
                        g = ground;
                        b = ground * 0.7f;
                    }

                    int offset = ((y * ImageWidth) + x) * 4;
                    pixels[offset] = isHdr ? r : Mathf.Clamp01(r);
                    pixels[offset + 1] = isHdr ? g : Mathf.Clamp01(g);
                    pixels[offset + 2] = isHdr ? b : Mathf.Clamp01(b);
                    pixels[offset + 3] = 1f;
                }
            }

            return pixels;
        }

        public static float[] ToFloats(Color[] colors)
        {
            float[] result = new float[colors.Length * 4];
            for (int i = 0; i < colors.Length; i++)
            {
                result[i * 4] = colors[i].r;
                result[(i * 4) + 1] = colors[i].g;
                result[(i * 4) + 2] = colors[i].b;
                result[(i * 4) + 3] = colors[i].a;
            }

            return result;
        }

        private static float Max(float[] rgba)
        {
            float max = float.MinValue;
            for (int i = 0; i < rgba.Length; i++)
            {
                if ((i & 3) != 3)
                {
                    max = Math.Max(max, rgba[i]);
                }
            }

            return max;
        }

        /// <summary>RGB の差: 絶対誤差の平均と最大、相対誤差（|a-b| / (b + 0.01)）の平均。</summary>
        private static string Compare(float[] actual, float[] expected)
        {
            if (expected == null || actual.Length != expected.Length)
            {
                return $"(length differs: {actual.Length} vs {expected?.Length})";
            }

            double absolute = 0;
            double relative = 0;
            double maximum = 0;
            long count = 0;
            for (int i = 0; i < actual.Length; i++)
            {
                if ((i & 3) == 3)
                {
                    continue;
                }

                double difference = Math.Abs(actual[i] - expected[i]);
                absolute += difference;
                relative += difference / (Math.Abs(expected[i]) + 0.01);
                maximum = Math.Max(maximum, difference);
                count++;
            }

            return $"meanAbs={absolute / count:F5} maxAbs={maximum:F3} meanRel={relative / count:F4}";
        }

        private static double Psnr(byte[] a, byte[] b)
        {
            if (a.Length != b.Length)
            {
                return double.NaN;
            }

            double sum = 0;
            for (int i = 0; i < a.Length; i++)
            {
                double difference = a[i] - b[i];
                sum += difference * difference;
            }

            double mse = sum / a.Length;
            return mse <= 0 ? 99.9 : 10.0 * Math.Log10(255.0 * 255.0 / mse);
        }

        private static T[] FlipRows<T>(T[] rgba, int width, int height)
        {
            T[] result = new T[rgba.Length];
            int stride = width * 4;
            for (int y = 0; y < height; y++)
            {
                Array.Copy(rgba, y * stride, result, (height - 1 - y) * stride, stride);
            }

            return result;
        }

        private static string HashCubemap(Cubemap cubemap)
        {
            using (IncrementalHash hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256))
            {
                for (int mip = 0; mip < cubemap.mipmapCount; mip++)
                {
                    foreach (CubemapFace face in Faces)
                    {
                        hash.AppendData(cubemap.GetPixelData<byte>(mip, face).ToArray());
                    }
                }

                return UnityImporterBackend.ToHex(hash.GetHashAndReset()).Substring(0, 16);
            }
        }

        private static string Save(string name, StringBuilder log)
        {
            Directory.CreateDirectory(OutputFolder);
            string path = $"{OutputFolder}/{name}.txt";
            File.WriteAllText(path, log.ToString());
            return path;
        }
    }
}
