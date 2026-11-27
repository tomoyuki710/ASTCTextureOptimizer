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
Phase 0/1（環境確認・圧縮/復号 PoC）段階。UI・適用・復元は未実装。

## 推奨 .gitignore
```
/[Aa]ssets/__AstcOptimizerTemp/
/[Aa]ssets/__AstcOptimizerTemp.meta
```
