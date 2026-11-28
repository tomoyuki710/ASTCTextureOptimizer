# RealTextures 取得元一覧

ASTC 圧縮の画質評価（色テクスチャ）を実画像で確認するための CC0 テクスチャ。

- 取得日: 2026-11-27
- ライセンス: すべて CC0 1.0 Universal（パブリックドメイン提供、クレジット表記不要）
  - Poly Haven: 各素材ページに「CC0 1.0 Universal - public domain dedication」と明記。ライセンス説明 https://polyhaven.com/license
  - ambientCG: 各素材ページに「All assets are released under the Creative Commons CC0 license」と明記。ライセンス説明 https://docs.ambientcg.com/license/
- 出力形式: すべて 1024x1024、8bit/チャンネルの PNG（不透明は RGB、アルファ付きは RGBA）

## 不透明の色テクスチャ（Poly Haven / Diffuse 1k PNG）

| ファイル名 | 取得元サイト | 素材名 / ID | 作者 | 素材ページ URL | ダウンロード URL | ライセンス | 取得日 | 加工内容 |
|---|---|---|---|---|---|---|---|---|
| Real_Rock_1k.png | Poly Haven | Rock Face 04 / `rock_face_04` | Dimitrios Savva | https://polyhaven.com/a/rock_face_04 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/rock_face_04/rock_face_04_diff_1k.png | CC0 | 2026-11-27 | 16bit RGB → 8bit RGB（四捨五入） |
| Real_WoodPlanks_1k.png | Poly Haven | Brown Planks 07 / `brown_planks_07` | Rob Tuytel | https://polyhaven.com/a/brown_planks_07 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/brown_planks_07/brown_planks_07_diff_1k.png | CC0 | 2026-11-27 | 16bit RGBA → 8bit RGB（四捨五入。元のアルファは全画素 255 のため除去） |
| Real_DenimFabric_1k.png | Poly Haven | Denim Fabric / `denim_fabric` | Rob Tuytel | https://polyhaven.com/a/denim_fabric | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/denim_fabric/denim_fabric_diff_1k.png | CC0 | 2026-11-27 | 8bit RGB のまま再保存（画素値の変更なし） |
| Real_BrickWall_1k.png | Poly Haven | Brick Wall 02 / `brick_wall_02` | Dimitrios Savva | https://polyhaven.com/a/brick_wall_02 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/brick_wall_02/brick_wall_02_diff_1k.png | CC0 | 2026-11-27 | 16bit RGB → 8bit RGB（四捨五入） |
| Real_ForestGround_1k.png | Poly Haven | Forest Ground 01 / `forrest_ground_01` | Rob Tuytel | https://polyhaven.com/a/forrest_ground_01 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/forrest_ground_01/forrest_ground_01_diff_1k.png | CC0 | 2026-11-27 | 16bit RGBA → 8bit RGB（四捨五入。元のアルファは全画素 255 のため除去） |
| Real_RustyMetal_1k.png | Poly Haven | Rusty Metal 02 / `rusty_metal_02` | Rob Tuytel | https://polyhaven.com/a/rusty_metal_02 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/rusty_metal_02/rusty_metal_02_diff_1k.png | CC0 | 2026-11-27 | 8bit RGB のまま再保存（画素値の変更なし） |
| Real_Plaster_1k.png | Poly Haven | Blue Plaster Weathered / `blue_plaster_weathered` | Amal Kumar | https://polyhaven.com/a/blue_plaster_weathered | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/blue_plaster_weathered/blue_plaster_weathered_diff_1k.png | CC0 | 2026-11-27 | 16bit RGBA → 8bit RGB（四捨五入。元のアルファは全画素 255 のため除去） |
| Real_FloorTiles_1k.png | Poly Haven | Blue Floor Tiles 01 / `blue_floor_tiles_01` | Rob Tuytel | https://polyhaven.com/a/blue_floor_tiles_01 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/blue_floor_tiles_01/blue_floor_tiles_01_diff_1k.png | CC0 | 2026-11-27 | 16bit RGBA → 8bit RGB（四捨五入。元のアルファは全画素 255 のため除去） |
| Real_PineBark_1k.png | Poly Haven | Pine Bark / `pine_bark` | Dimitrios Savva | https://polyhaven.com/a/pine_bark | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/pine_bark/pine_bark_diff_1k.png | CC0 | 2026-11-27 | 16bit RGB → 8bit RGB（四捨五入） |
| Real_SparseGrass_1k.png | Poly Haven | Sparse Grass / `sparse_grass` | Amal Kumar | https://polyhaven.com/a/sparse_grass | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/sparse_grass/sparse_grass_diff_1k.png | CC0 | 2026-11-27 | 16bit RGB → 8bit RGB（四捨五入） |

## アルファ付きの色テクスチャ（ambientCG / 1K-PNG）

Poly Haven のテクスチャには Opacity（不透明度）マップを持つ素材が見当たらなかったため、ambientCG を使用した。

| ファイル名 | 取得元サイト | 素材名 / ID | 素材ページ URL | ダウンロード URL | ライセンス | 取得日 | 加工内容 |
|---|---|---|---|---|---|---|---|
| RealAlpha_Leaf_1k.png | ambientCG | Leaf 001 / `Leaf001` | https://ambientcg.com/a/Leaf001 | https://ambientcg.com/get?file=Leaf001_1K-PNG.zip | CC0 | 2026-11-27 | ZIP から `Leaf001_1K-PNG_Color.png`（RGB 部分）と `Leaf001_1K-PNG_Opacity.png`（グレースケール）を取り出し、RGBA に合成。Color に元々含まれていたアルファは Opacity と完全一致（差分 0） |
| RealAlpha_WireFence_1k.png | ambientCG | Fence 006 / `Fence006` | https://ambientcg.com/a/Fence006 | https://ambientcg.com/get?file=Fence006_1K-PNG.zip | CC0 | 2026-11-27 | ZIP から `Fence006_1K-PNG_Color.png`（RGB）と `Fence006_1K-PNG_Opacity.png`（グレースケール）を取り出し、RGBA に合成 |

### アルファの分布（参考）

| ファイル名 | alpha=0 | alpha=255 | 中間値（1〜254） |
|---|---|---|---|
| RealAlpha_Leaf_1k.png | 64.5% | 34.2% | 1.3%（ほぼ 2 値） |
| RealAlpha_WireFence_1k.png | 85.7% | 1.0% | 13.2%（細い針金のアンチエイリアス縁が多い） |

## 変換方法

- 16bit → 8bit は `round(v * 255 / 65535)` で四捨五入（上位バイト切り捨てではない）。
- 変換・合成は Python（Pillow + pypng + numpy）で実施。リサイズ・色空間変換・ガンマ補正は行っていない。

## 法線マップとデータ用テクスチャ（Poly Haven / nor_gl・arm 1k PNG）

Phase 5（法線マップとデータ用テクスチャの評価）の確認用。上の不透明の色テクスチャと同じ素材の、法線（OpenGL 形式、Y+）と ARM（R = Ambient Occlusion、G = Roughness、B = Metallic）。

- 取得日: 2026-11-28
- ライセンス: CC0（上と同じ。https://polyhaven.com/license）
- Import 設定: RealNormal_* は Texture Type = Normal map、RealARM_* は Texture Type = Default・sRGB オフ（その他は既定値）

| ファイル名 | 素材名 / ID | 作者 | 素材ページ URL | ダウンロード URL | 加工内容 |
|---|---|---|---|---|---|
| RealNormal_Rock_1k.png | Rock Face 04 / `rock_face_04` | Dimitrios Savva | https://polyhaven.com/a/rock_face_04 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/rock_face_04/rock_face_04_nor_gl_1k.png | 8bit RGB のまま再保存（画素値の変更なし） |
| RealARM_Rock_1k.png | Rock Face 04 / `rock_face_04` | Dimitrios Savva | https://polyhaven.com/a/rock_face_04 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/rock_face_04/rock_face_04_arm_1k.png | 8bit RGB のまま再保存（画素値の変更なし） |
| RealNormal_WoodPlanks_1k.png | Brown Planks 07 / `brown_planks_07` | Rob Tuytel | https://polyhaven.com/a/brown_planks_07 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/brown_planks_07/brown_planks_07_nor_gl_1k.png | 8bit RGBA → 8bit RGB（元のアルファは全画素 255 のため除去） |
| RealARM_WoodPlanks_1k.png | Brown Planks 07 / `brown_planks_07` | Rob Tuytel | https://polyhaven.com/a/brown_planks_07 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/brown_planks_07/brown_planks_07_arm_1k.png | 8bit RGBA → 8bit RGB（元のアルファは全画素 255 のため除去） |
| RealNormal_BrickWall_1k.png | Brick Wall 02 / `brick_wall_02` | Dimitrios Savva | https://polyhaven.com/a/brick_wall_02 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/brick_wall_02/brick_wall_02_nor_gl_1k.png | 8bit RGB のまま再保存（画素値の変更なし） |
| RealARM_BrickWall_1k.png | Brick Wall 02 / `brick_wall_02` | Dimitrios Savva | https://polyhaven.com/a/brick_wall_02 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/brick_wall_02/brick_wall_02_arm_1k.png | 8bit RGB のまま再保存（画素値の変更なし） |
| RealNormal_RustyMetal_1k.png | Rusty Metal 02 / `rusty_metal_02` | Rob Tuytel | https://polyhaven.com/a/rusty_metal_02 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/rusty_metal_02/rusty_metal_02_nor_gl_1k.png | 8bit RGB のまま再保存（画素値の変更なし） |
| RealARM_RustyMetal_1k.png | Rusty Metal 02 / `rusty_metal_02` | Rob Tuytel | https://polyhaven.com/a/rusty_metal_02 | https://dl.polyhaven.org/file/ph-assets/Textures/png/1k/rusty_metal_02/rusty_metal_02_arm_1k.png | 8bit RGB のまま再保存（画素値の変更なし） |
