# ASTC Texture Optimizer

English | [日本語](README.ja.md)

A Unity Editor tool that helps you choose the ASTC format for Android textures.

It actually imports each texture as ASTC in Unity and measures the quality by comparing the result with the original image. Among the formats that meet the quality level, it recommends the ASTC format (block size) with the smallest size. You can check a recommendation by eye in the comparison window before applying it to the Import settings, and you can revert to the original settings at any time.

![The comparison window in action (side by side, zooming to the worst area, diff view)](images/en/demo_compare.gif)

![The whole analysis window](images/en/00_overview.png)

## Features

- **Judged by actual import results**: The six formats from ASTC 4x4 to 12x12 are actually imported and decoded in Unity, and compared with the original image (uncompressed). No estimation or simulated compression is used.
- **Evaluation for each usage**: Color, color with alpha, normal maps and data textures (masks and so on, sRGB off) are each evaluated in a way that suits them.
- **Quality improvement suggestions**: For textures whose current settings do not meet the quality level, a format that meets it is suggested (the size increases).
- **Full-size comparison window**: Show the original image, the current settings and a candidate side by side, and check them with zoom, diff and "worst area".
- **Apply and revert**: Apply to the Android Import settings one by one or all at once. Revert to the original settings using the saved records.
- **Cache**: Measured values are saved, and only textures that changed are measured again.
- **Japanese and English display**: You can choose the display language. By default it follows the OS language.

## Requirements

| Item | Details |
|---|---|
| Unity | 6000.0 or later (tested only with 6000.3.28f1 on the Windows Editor) |
| Module | Android Build Support |
| Build target | Android (the tool does not switch it; switch it beforehand) |
| Texture compression override | Keep "Texture Compression" under "Asset Import Overrides" in the Build Profiles window (File > Build Profiles) at "No Override" (the default). If it is overridden with Force Fast Compressor or similar, the measurements would use a compression different from the actual build, so analysis is not run |

If a requirement is not met, the reason is shown in red at the top of the analysis window.

## Installation

1. Open **Window > Package Manager** in Unity.
2. Choose **Install package from git URL...** from the **+** button at the top left.
3. Enter the following URL and press **Install**.

```
https://github.com/tomoyuki710/ASTCTextureOptimizer.git?path=/Packages/com.tn.astc-texture-optimizer
```

This URL installs the latest version (the main branch). To pin a version, add `#` and a version tag to the end of the URL (for example, `#v1.2.2`). The list of tags is on [Tags](https://github.com/tomoyuki710/ASTCTextureOptimizer/tags).

```
https://github.com/tomoyuki710/ASTCTextureOptimizer.git?path=/Packages/com.tn.astc-texture-optimizer#v1.2.2
```

To keep the temporary folder that is created only during analysis out of Git, we recommend adding the following two lines to your project's `.gitignore`.

```
/[Aa]ssets/__AstcOptimizerTemp/
/[Aa]ssets/__AstcOptimizerTemp.meta
```

## Quick start

1. Set the build target to Android.
2. Open **Tools > ASTC Texture Optimizer**.
3. Select textures or folders in the Project window.
4. Press "**Analyze selected**".
5. Check the quality with "**Compare**" on a result row, and press "**Apply**" if there is no problem.

## Usage

### 1. Open the window

**Tools > ASTC Texture Optimizer** opens the "ASTC Optimizer" window. Opening it does nothing by itself.

![The analysis window](images/en/01_analysis_window.png)

(To make the text easier to read, the images that explain operations were taken with a narrow window and enlarged 2x. Therefore the right side of the result rows is cut off.)

| No. | Name | Description |
|---|---|---|
| 1 | Quality level | Choose the level used for judging ([4. Quality level](#4-quality-level)). |
| 2 | Language | Choose the display language from "Auto (OS language)", "日本語" and "English" ([8. Display language](#8-display-language)). |
| 3 | Analyze selected | Analyzes the textures selected in the Project window. The button shows the number of textures to analyze. |
| 4 | Cache | The number and size of saved measurements. "Delete all cache" deletes them ([7. Cache](#7-cache)). |
| 5 | Summary | The number analyzed, the number for each status, the texture memory saved (estimate) and the size increase from quality improvements. |
| 6 | Apply all / revert all | "Apply all recommended" and "Revert all applied" ([6. Apply and revert](#6-apply-and-revert)). |
| 7 | Result list | The result for each texture ([3. Reading the results](#3-reading-the-results)). |

### 2. Analyze

1. Select textures or folders in the Project window. You can select several. When you select a folder, all textures (Texture2D) under it are analyzed.
2. Check the number of textures to analyze on the button (for example, "Analyze selected (20)").
3. Press "**Analyze selected**".

- Analysis does not change the original images, `.meta` files or Import settings. Textures are copied to a temporary folder (`Assets/__AstcOptimizerTemp/`), imported there, and deleted when finished.
- Only textures (Texture2D) under `Assets/` are analyzed. Selected items that are not analyzed (assets in `Packages/`, assets that are not Texture2D such as materials) are "Excluded".
  - Before you press the button, the number is shown to the right of the button, like "Excluded: 2". Hover over it to see the items and reasons.
  - After you press the button, the items and reasons are shown as "Excluded:".
- The button cannot be pressed when there are no textures to analyze.
- During analysis, Unity keeps importing for each candidate format. While it does, "Importing" is shown and the Editor stops, so **the Editor can hardly be used**. Analyze folders with many textures when you can take a break.
  - To stop, press "Cancel". Evaluated results are kept, and "Resume" continues from where it stopped.
  - From the second time on, textures that have not changed use the saved measurements (cache), so analysis finishes with almost no imports.

During analysis, the progress is shown at the top of the window.

![Progress during analysis](images/en/02_analysis_progress.png)

| No. | Description |
|---|---|
| 1 | Progress (number processed / total) |
| 2 | Breakdown of the counts (cache reused, analyzed this run, failed and so on), the texture being analyzed and its usage, the current step, and the elapsed and estimated remaining time |
| 3 | "Cancel": stops when the current step finishes |

If you stopped the analysis, or it was interrupted because the Editor was closed, "**Resume (continue analysis)**" is shown the next time. It continues the analysis, reusing the candidates already evaluated.

### 3. Reading the results

The badge at the left of each row is the result.

| Badge | Meaning |
|---|---|
| **Recommended** (green) | There are formats that meet the quality level and are smaller than now. The smallest of them is recommended. |
| **Improve quality** (blue) | With the current settings, the difference from the original image exceeds the quality level. A format that meets it is suggested (the size increases). |
| **Keep current** (gray) | No format smaller than now meets the quality level. The current settings are kept. |
| **Check needed** (orange) | Could not be judged automatically. Read the reason and check in the comparison window. |
| **Failed** (red) | Could not be analyzed. The reason is shown. |
| **Not applicable**, **Not analyzed**, **Interrupted** (dark gray) | Textures that are not evaluated, textures not measured yet, and textures whose analysis was stopped. |

![Result rows](images/en/03_result_rows.png)

| No. | Description |
|---|---|
| 1 | "Compare": opens the comparison window ([5. Check in the comparison window](#5-check-in-the-comparison-window)). |
| 2 | The result badge. |
| 3 | "Apply": applies the suggestion of this row. |
| 4 | On applied rows, "Revert" is shown instead of "Apply". |
| 5 | Applied rows are marked "[Applied: format]". |

To the right of the buttons, "file name \| usage \| current format \| recommended format \| saving (size increase for quality improvements) \| reason" is shown. When there are warnings, " (N warnings: hover to see)" is added, and hovering shows them.

### 4. Quality level

Choose it with "Quality level" at the top of the window.

| Level | Approach |
|---|---|
| Strict (quality first) | Only textures whose quality drops little are moved to smaller formats. |
| Standard (default) | Balances quality and size. |
| Loose (size first) | Allows some visible degradation and prioritizes size. |

- Changing the level re-judges the list shown using only the saved measurements (no imports, so it finishes quickly).
- Judging is done on mip 0 (full size).
- The values of the levels are provisional values tuned with test images. In particular, "Standard" and "Loose" for normal maps and data textures are tentative.

### 5. Check in the comparison window

Pressing "**Compare**" on a row opens the "ASTC Compare" window. It shows full-size images decoded from the actual import results for Android.

The images shown first depend on the result.

| Result | A | B | C |
|---|---|---|---|
| Improve quality | Original image (Reference (uncompressed)) | Current settings | Suggested format |
| Recommended and others (a candidate exists) | Current settings | Recommended format | None |
| No candidate (Keep current and others) | Original image | Current settings | None |

![Comparison window (recommended)](images/en/04_compare_recommend.png)

| No. | Name | Description |
|---|---|---|
| 1 | A, B, C | Choose the images to show: the original image "Reference (uncompressed)", the current settings "Current (format)", or one of the six ASTC formats. Formats are marked with their result ([Passed], [Rejected], [Not evaluated] and so on) and "★Recommended". Choosing "(none)" for C shows two images. |
| 2 | Fit, 100% | "Fit" shows the whole image, and "100%" shows it at full size (1 texel = 1 screen pixel). |
| 3 | Display settings | Channel (Rgb / Red / Green / Blue / Alpha / Normal), alpha background (Checker / Black / White / Gray; available only for Color (with alpha)), layout (Side By Side / Toggle). |
| 4 | Toggle (Space) | Switches to a single image and shows A → B → C in turn each time you press it. The Space key also switches. |
| 5 | Diff | Shows the second and later images as colors that indicate the difference from A. |
| 6 | Go to the worst area | Zooms in on the area where the last image (B for two images, C for three; the one before it if that is the original image) differs most from the original image, and outlines it. |
| 7 | Image information | The name, dimensions and size of each image, and the current zoom. |
| 8 | Apply | Applies the format of that image to the Import settings ([Apply from the comparison window](#apply-from-the-comparison-window)). |

Mouse operations are linked across all images.

| Operation | Effect |
|---|---|
| Wheel | Zooms in or out around the mouse position (12.5% to 3200%). |
| Drag (left or middle button) | Moves the area shown. |
| Scroll bars | Move the area shown. |

#### Textures to improve quality

Rows marked "Improve quality" open with three images side by side: the original image, the current settings and the suggested format. You can compare how far the current settings are from the original image, and how much closer the suggestion gets.

![Comparison window (three images for quality improvement)](images/en/05_compare_improve.png)

#### Diff

Pressing (1) "Diff" shows the second and later images as colors that indicate the difference from A. Black means the same, and the difference grows in the order blue → green → yellow → red. The difference that turns red depends on the usage.

- Color: color difference (ΔE2000) of 5 or more
- Normal map: difference in normal direction of 10 degrees or more
- Data texture: maximum difference of the R, G, B and A values of 0.1 or more

![Diff view](images/en/06_compare_diff.png)

#### Worst area

Pressing (1) "Go to B's worst area" ("Go to C's ..." for three images) shows the area that differs most from the original image, at the zoom where the outline fills the view. The area is outlined.

![Worst area](images/en/07_compare_worst.png)

#### Formats not evaluated yet

Analysis measures only the formats needed for judging. When you choose (1) a format that has not been measured yet ([Not evaluated]) and press "Go to the worst area", a message and (2) the "**Evaluate**" button are shown. Pressing it measures the format in a few seconds and shows its worst area. The measurements are saved to the cache, so they are shown instantly next time. The result (recommended and so on) does not change.

![A format not evaluated yet, and "Evaluate"](images/en/08_compare_evaluate.png)

#### Normal maps

Normal maps open in the (1) "Normal" view. Instead of the stored values, the decoded normals are shown as colors, which makes them easier to compare. Choosing R / G / B / A shows the stored values.

![Comparing normal maps](images/en/09_compare_normal.png)

### 6. Apply and revert

#### Apply one by one

Press "**Apply**" on a row.

- "Recommended" rows are applied immediately.
- For "Improve quality" rows, a dialog shows how many percent the size increases. Choose "Apply" to apply.

#### Apply all at once

Pressing "**Apply all recommended (N, saves X MiB)**" shows a dialog with the number and the saving. Choose "Apply" to apply all "Recommended" rows not applied yet.

- "Improve quality" rows are not included (apply them one by one with "Apply" on each row).
- Textures already applied (including those where another format was applied in the comparison window) are not included. They are not overwritten.
- A progress bar is shown while applying, and you can cancel it. Even if you cancel, the textures already applied can be reverted one by one.

#### Apply from the comparison window

At the right end of the image information rows (A, B, C) of the comparison window, an "**Apply**" button for that format is shown. Use it when you want to try and apply a format other than the recommended one, or apply an "Improve quality" format after checking it by eye.

- It is not shown on the rows of the reference (uncompressed) and of the format that is the same as the current settings.
- Pressing it shows a confirmation dialog with the format, the result ([Passed], [Rejected], [Not evaluated] and so on) and the change in texture memory. A warning is shown for formats that did not pass or have not been evaluated yet.
- The row of the applied format shows "Applied" and "**Revert**". You can also apply another format with its "Apply" button. Reverting returns to the settings before the first apply.
- Applying or reverting in the comparison window is reflected immediately in the list of the analysis window ("[Applied: format]" and "Revert").
- Textures applied in the comparison window are not overwritten by "Apply all recommended".
- Applying does not change the "Current" image of the comparison window or the results in the list; they stay as analyzed. To judge again with the current settings, analyze again.

#### What applying changes

- An override is created in the Android settings, and only the **format** and **Compressor Quality** (quality first = Best) are changed. Other values such as the max size stay as they are now.
- The original image, the settings of other platforms, the dimensions and the mip count are not changed.
- After applying, the tool checks that the actual import result is as expected. If not, that texture is reverted.

In the following cases, nothing is changed and the reason is shown.

- The original image or the Import settings changed after analysis (analyze again)
- The file is read-only
- During analysis, in Play Mode, or while compiling

#### Revert

- Revert one by one with "**Revert**" on a row, or all at once with "**Revert all applied (M)**".
- The `.meta` file returns to the same content as before applying.
- Textures whose Import settings were changed by hand after applying are reverted after a confirmation dialog (when reverting all at once, they are left as they are, and you can revert them one by one with "Revert" on each row).
- The records used to revert are saved in the project's `Library/ASTCTextureOptimizer/Transactions/`. **If you delete the Library folder, this tool can no longer revert** (use Git or similar to restore).

### 7. Cache

- Measured values are saved in the project's `Library/ASTCTextureOptimizer/Cache/`. The images themselves are not saved.
- Textures whose original image and Import settings have not changed are judged with the saved values, without importing, even if analyzed again.
- When only the format and Compressor Quality change (including apply and revert), the measurements of the candidates are reused.
- "Delete all cache" deletes them. The next analysis measures everything again.

### 8. Display language

Choose the display language of the tool with "Language" at the top right of the analysis window. Both the analysis window and the comparison window switch.

| Option | Display |
|---|---|
| Auto (OS language) (default) | Japanese if the OS language is Japanese, otherwise English |
| 日本語 | Japanese |
| English | English |

- The setting is saved in Unity's EditorPrefs. It is shared by all projects on this computer.
- You can switch even during analysis. The reasons and warnings in the list also switch immediately, without analyzing again.
- The details of errors when something failed stay in the language at the time of analysis. Messages from Unity or .NET are not translated.

## What is analyzed

| Usage | Condition | Evaluation |
|---|---|---|
| Color | Texture Type is Default, sRGB on, alpha fully opaque | Color difference (ΔE2000), SSIM, worst local values |
| Color (with alpha) | Same as above, with pixels whose alpha is not opaque | Alpha error, and color difference when composited over black, white and gray backgrounds |
| Normal map | Texture Type is Normal map | Difference in normal direction (angle). Decoded according to the Android Normal Map Encoding (DXT5nm and so on) |
| Color (HDR) | HDR images (EXR, HDR), Texture Type is Default, sRGB on | Decoded back to HDR values and measured with the same metrics as Color at several exposures. The judgment uses the values at the worst exposure |
| Data (Linear) | Texture Type is Default, sRGB off (masks and so on) | Error of each of the R, G, B and A values. For channels with values near only 0 or 1 (such as Metallic), the difference in classification at 0.5 is also checked |

### Cube textures such as skyboxes

Textures whose Texture Shape is Cube (with Texture Type Default) can also be analyzed.

- The six faces are evaluated as one image, placed side by side. In the comparison window they are shown from left to right in the order +X, −X, +Y, −Y, +Z, −Z.
- The size shown is the size of one face, and the memory is the total of the six faces.
- Whether the seams between faces are visible is not evaluated. If that matters, check it in Unity's Scene view or a similar view.
- Cube textures made from HDR images (EXR, HDR) can also be analyzed (see "HDR images (EXR, HDR)" below).

### HDR images (EXR, HDR)

On Android, an HDR image is stored in one of the following two ways. Both can be analyzed, for 2D and for Cube (skyboxes).

| Current Android format | Content | Candidates |
|---|---|---|
| ASTC (4x4 to 12x12; this is Unity's default) | HDR values stored in LDR ASTC with the RGBM encoding (a brightness multiplier in alpha) | The 6 ASTC formats |
| ASTC HDR (4x4 to 12x12) | ASTC that holds the HDR values as they are | The 6 ASTC HDR formats |

- Candidates are searched only within the same family as the current format. A change from ASTC to ASTC HDR (or the reverse) is not suggested, because some devices do not support ASTC HDR.
- HDR values cannot be shown on screen as they are, so the evaluation uses images at several exposures. The exposure range is decided automatically from the brightness of the texture (from the exposure where bright areas are not blown out to the exposure where dark areas become visible). The judgment uses the worst value in that range.
- In the comparison window, "Exposure" in the toolbar switches the exposure to look at. When the window opens, it is set to the exposure with the largest degradation. "Go to the worst area" switches to that exposure before moving.
- Alpha is not evaluated.
- The evaluation uses the result of decoding in the Unity Editor. It can differ from how the texture looks on a device (tone mapping and exposure settings).
- Only projects whose color space is Linear are supported.

The following textures are not collected for analysis. When selected directly, they are "Excluded" with a reason. When a folder is selected, they are counted neither in the number nor in "Excluded".

- Assets outside `Assets/` (`Packages/`, `Library/` and so on), the tool's temporary folder, and assets reached through symbolic links
- Assets without Import settings (TextureImporter). These are assets that only contain a Texture2D, such as Texture2D `.asset` files created by scripts, fonts, TextMesh Pro fonts and terrains. Their format is decided by the script or the asset that creates them, so this tool cannot change it.

The following textures are analyzed, but shown as "Not applicable" with a reason in the list.

- HDR images (EXR, HDR) with sRGB off, with a Texture Type other than Default, or in a project whose color space is Gamma
- Shapes other than 2D and Cube (arrays, 3D)
- Cube textures whose Texture Type is not Default
- Texture Types other than Default and Normal map, such as Sprite and Lightmap
- Textures whose current Android settings use a format other than ASTC (for HDR images, other than ASTC and ASTC HDR; LDR images set to ASTC HDR are also not applicable)

## How judging works

1. The original image is imported uncompressed (RGBA32; RGBAHalf for HDR images) and used as the reference for comparison.
2. The current settings and each candidate format (Compressor Quality is Best) are actually imported and decoded in Unity.
3. They are compared with the reference using metrics for each usage. Not only the overall average but also the worst value of each local area (tile) is checked.
4. Among the candidates whose difference from the original image is within the quality level and that are not much worse than the current settings, the smallest is recommended.

- Judging is done on mip 0 (full size). All mips are measured and saved.
- The size is an estimate of the texture memory (including mips) calculated from the number of ASTC blocks.

## Limitations and notes

- Meeting the numeric quality level does not guarantee that there is no visible degradation. Check by eye in the comparison window before applying.
- The appearance on actual devices or under lighting is not guaranteed.
- The alpha test cutoff is not read from materials. Textures with alpha are judged as semi-transparent.
- Tested only on Windows with a display scale of 100%. The full-size display at high-DPI display scales has not been checked.
- During analysis, Unity keeps importing, so the Editor can hardly be used.
- The content of the comparison window is lost when the Editor reloads scripts (press "Compare" again).

## Files created by the tool

| Location | Content |
|---|---|
| `Library/ASTCTextureOptimizer/Cache/` | Cache of measurements |
| `Library/ASTCTextureOptimizer/Transactions/` | Records used to revert |
| `Library/ASTCTextureOptimizer/Jobs/LastJob.json` | Progress of analysis (for resuming after an interruption) |
| `Assets/__AstcOptimizerTemp/` | Temporary folder during analysis (deleted when finished) |

## Repository structure

| Location | Content |
|---|---|
| `Packages/com.tn.astc-texture-optimizer/` | The package itself. `README.en.html` is this README combined into one file with images (`README.html` is the Japanese version). |
| `Assets/AstcOptimizerDev/` | For development and testing (tests, generating test images). Not included in the package. |
| `images/en/` | Images of this README (the Japanese version uses `images/`) |

## About the images in the screenshots

The textures in the screenshots are CC0 assets from [Poly Haven](https://polyhaven.com/) and [ambientCG](https://ambientcg.com/). The list of sources is in `Assets/AstcOptimizerDev/RealTextures/SOURCES.md` (the images themselves are not included in the repository).

## License

MIT License. See [LICENSE](LICENSE).
