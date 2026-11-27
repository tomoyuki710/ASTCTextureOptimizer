# ASTC Texture Optimizer (開発中 / Work in progress)

Unity Editor 専用ツール。Android 向けの実際の ASTC インポート結果をテクスチャごとに評価し、
画質基準を満たす最小の ASTC ブロックサイズ / Compressor Quality を推奨する。

- Target: Unity 6 (6000.0 or later)
- Tested: Unity 6000.3.28f1 (Windows Editor, Android Build Support)
- Other Unity versions have not been tested.

## 対象範囲
- 対象は現在のプロジェクトの `Assets/` 配下のテクスチャのみ。
  `Packages/`、`Library/`、ツールの一時評価フォルダ `Assets/__AstcOptimizerTemp/` は対象外。

## 現状
開発中（Phase 3a）。画質評価・候補探索・比較ビューまで実装。キャッシュ・一覧・適用・復元は未実装。
画質の閾値は仕様の暫定値（Strict）で、実画像では削減提案がほとんど出ない。比較ビューで目視しながら校正する予定。

## 使い方（現段階）
1. Active build target を Android にする（ツールは切り替えない）。
2. `Tools/ASTC Texture Optimizer` を開く。開いただけでは解析しない。
3. Project ウィンドウで `Assets/` 配下のテクスチャまたはフォルダを選択し、「選択した素材を解析」を押す。
   - Quality: Best（既定）/ Normal / Fast / Exhaustive。
   - Compare: 全候補を評価して比較するだけ（推奨・設定変更はしない）。閾値の確認に使う。
   - 解析中は Unity のインポートが同期で走るため Editor の応答が遅くなる。キャンセルは次の候補の境界で反映される。
4. 結果の「比較」で比較ウィンドウを開く。解析だけでは元画像・.meta・Import Settings は変更しない。

## 比較ビュー（原寸比較）
- A / B に、参照（非圧縮）・現行・任意の候補（6 形式 x 3 Quality）を選べる。表示するのは実際の Android インポート結果を
  復号したフル解像度のデータ（縮小サムネイルや模擬画像ではない）。生成は A/B の選択や mip の変更時だけ行う。
- 倍率: Fit / 100% / 200% / 400% / 800%。100% は 1 テクセル = 1 物理ピクセル（OS の表示スケールを考慮）。
  マウスホイールでカーソル位置を保ったまま拡大縮小、ドラッグまたはスクロールバーでパン。左右は常に同じ位置・倍率。
- A/B 切替: ボタンまたは Space（表示位置・倍率・mip・補間などは保持）。並べ方は Side By Side / Toggle。
- 補間 Point（既定）/ Bilinear、チャンネル RGB/R/G/B/A、アルファの背景、差分ヒートマップ（ΔE2000）、最悪タイルへの移動。
- 情報行に、倍率・表示サイズ・表示中の画像座標範囲・pixelsPerPoint・生成/復号/指標計算の回数を表示する。

### 制約
- 画質の無劣化は保証しない。数値評価の合格は見えない劣化がないことを意味しない。最終判断は目視で行う。
- 原寸表示の確認は Windows・表示スケール 100%（pixelsPerPoint 1）でのみ行った。高 DPI のスケールは未検証。
- 3D のライティング付き表示や実機での見え方は保証しない。
- 比較結果と画像はメモリ内だけに保持する（Editor の再読込で破棄される）。

## 推奨 .gitignore
```
/[Aa]ssets/__AstcOptimizerTemp/
/[Aa]ssets/__AstcOptimizerTemp.meta
```
