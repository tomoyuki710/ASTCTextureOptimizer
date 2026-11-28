# Changelog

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
