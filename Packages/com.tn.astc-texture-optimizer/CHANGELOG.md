# Changelog

## [1.2.2] - 2026-12-04

### Changed
- The diff heatmap in the comparison window is about 10 times faster. For a Cube texture whose face is 4096 (about 100 million pixels), it took about 2.5 minutes and now takes about 14 seconds. It also no longer allocates several GB of working memory. The colors shown are identical.

## [1.2.1] - 2026-12-04

### Fixed
- The comparison window showed no image and raised "Texture has out of range width" for Cube textures whose face is 4096 or larger, because the six faces placed side by side exceeded the maximum texture size (16384). The display textures are now split per face and drawn side by side. The appearance is unchanged, except that with Bilinear filtering the colors of adjacent faces no longer blend at the face borders of such large Cube textures.

## [1.2.0] - 2026-12-04

### Added
- Cube textures such as skyboxes (Texture Shape: Cube, Texture Type: Default) can now be analyzed, compared, applied and reverted. The six faces are evaluated as one image placed side by side, the size shown is the size of one face, and the memory is the total of the six faces.
- HDR images (EXR, HDR) can now be analyzed, for 2D and Cube, when the current Android format is ASTC (Unity's default, which stores HDR values with the RGBM encoding) or ASTC HDR. The texture is decoded back to HDR values and measured at several exposures chosen from its brightness, and the judgment uses the worst value. Candidates are searched only within the same family as the current format (ASTC or ASTC HDR). HDR images with sRGB off, or in a project whose color space is Gamma, are still not applicable.
- The comparison window has an "Exposure" selector for HDR textures. It opens at the exposure with the largest degradation.

## [1.1.3] - 2026-12-04

### Changed
- Analysis is about 10% faster again. The temporary working folder and working copy are now reused for the whole analysis job instead of being created, imported once with default settings and deleted for every texture. The measured values are bit-identical, so existing caches remain valid.

## [1.1.2] - 2026-12-04

### Changed
- Analysis is about 15% faster. The measured values are bit-identical to the previous version, so existing caches remain valid.
  - The SHA-256 of the imported raw data is no longer computed during analysis (it was only used for verification).
  - Summed-area tables, normal map decoding and angles, per-channel metrics of data textures, percentile binning and gradients now run in parallel.
  - The gradient table of the original image is built once per texture instead of once per evaluated format.

### Added
- Profiler markers (`AstcOptimizer.*`) for each stage of the analysis, visible in the Profiler window.

## [1.1.1] - 2026-11-29

### Fixed
- For textures with no candidate (such as "Keep current"), the comparison window opened with the current settings in A and the original image in B, so "Go to B's worst area" pointed to the original image. It now opens with the original image in A and the current settings in B.
- "Go to the worst area" now targets the last image that is not the original image, and its label follows it (for example, "Go to A's worst area" when B is the original image). It cannot be pressed when only the original image is shown.

## [1.1.0] - 2026-11-29

### Added
- Apply and revert from the comparison window. Each image information row (A, B, C) has an "Apply" button for its format, so any format can be applied, including formats other than the recommended one and formats not evaluated yet. A confirmation dialog shows the result of the format and the change in texture memory, with a warning for formats that did not pass or have not been evaluated.
- The row of the applied format shows "Applied" and "Revert". Another format can be applied again from the same window; reverting returns to the settings before the first apply.
- Applying or reverting in either window is reflected immediately in the other window.

### Changed
- "Apply all recommended" no longer overwrites textures that are already applied (including textures where another format was applied in the comparison window). They are skipped even if the list was not refreshed yet.

## [1.0.0] - 2026-11-29

First release.

### Added
- Analysis window (Tools > ASTC Texture Optimizer): analyzes the textures and folders selected in the Project window, shows the number of target textures before analysis, and runs as a job with progress, Cancel and Resume (the job continues even if the window is closed).
- Judging by actual import results: the six formats from ASTC 4x4 to 12x12 are imported and decoded in Unity and compared with the uncompressed original image. The smallest format that meets the quality level is recommended.
- Evaluation for each usage: color (ΔE2000, SSIM, worst tile), color with alpha (alpha error and composites over backgrounds), normal maps (angle difference, DXT5nm / XYZ decoding) and data textures (per-channel error and classification mismatch).
- Quality levels: Strict (quality first), Standard and Loose (size first). Changing the level re-judges the list with saved measurements only.
- Quality improvement suggestions for textures whose current settings do not meet the quality level.
- Comparison window: up to three full-size images side by side, zoom and pan linked across images, diff view, "worst area", toggle, channels and on-demand evaluation of formats not evaluated yet.
- Apply and revert: apply recommendations one by one or all at once to the Android Import settings, and revert to the original settings using records saved in the Library folder.
- Cache of measurements in the Library folder, so that only changed textures are measured again.
- Japanese and English display. The language can be chosen in the analysis window; by default it follows the OS language.

### Notes
- Only textures under `Assets/` that have Import settings (TextureImporter) are analyzed.
- Tested only with Unity 6000.3.28f1 on the Windows Editor.
