using System;
using System.Collections.Generic;
using UnityEngine;
using Object = UnityEngine.Object;

namespace AstcTextureOptimizer.Editor
{
    /// <summary>
    /// 比較ペインに表示する画像 1 枚分。Texture2D の上限（幅・高さ）を超える画像は、複数のテクスチャ（タイル）に分けて持つ。
    /// 面が大きい Cube（6 面を横に並べた画像）は幅が上限を超えるので、面ごとに分ける。上限以下の画像はタイルが 1 枚。
    /// 使い終わったら <see cref="Destroy"/> で破棄する。
    /// </summary>
    public sealed class PreviewTexture
    {
        /// <summary>表示用テクスチャの名前（残っていないかの確認に使う）。</summary>
        public const string TextureName = "AstcOptimizerPreview";

        private readonly Tile[] _tiles;

        private PreviewTexture(int width, int height, Tile[] tiles)
        {
            Width = width;
            Height = height;
            _tiles = tiles;
        }

        /// <summary>画像全体の幅（Cube は面幅 × 面の数）。</summary>
        public int Width { get; }

        public int Height { get; }

        public IReadOnlyList<Tile> Tiles => _tiles;

        /// <summary>
        /// 画像を、幅と高さが <paramref name="maxSize"/> 以下の範囲に分ける（画像座標。左下が原点）。
        /// 幅も高さも上限以下なら 1 枚。幅が上限を超えるときは面ごとに分け、面幅も上限を超えるときはさらに上限ごとに分ける。
        /// 高さが上限を超えるときは上限ごとに分ける。
        /// </summary>
        public static RectInt[] ComputeTiles(int width, int height, int faceCount, int maxSize)
        {
            if (width <= 0 || height <= 0 || maxSize <= 0)
            {
                throw new ArgumentException(Loc.T("寸法と上限は正の値にする。", "The size and the limit must be positive."));
            }

            List<int> columnEdges = new List<int> { 0 };
            if (width <= maxSize)
            {
                columnEdges.Add(width);
            }
            else
            {
                int faces = Mathf.Max(1, faceCount);
                int faceWidth = width / faces;
                for (int face = 0; face < faces; face++)
                {
                    int end = face == faces - 1 ? width : (face + 1) * faceWidth;
                    AddEdges(columnEdges, end, maxSize);
                }
            }

            List<int> rowEdges = new List<int> { 0 };
            AddEdges(rowEdges, height, maxSize);

            List<RectInt> tiles = new List<RectInt>();
            for (int row = 0; row < rowEdges.Count - 1; row++)
            {
                for (int column = 0; column < columnEdges.Count - 1; column++)
                {
                    int x = columnEdges[column];
                    int y = rowEdges[row];
                    tiles.Add(new RectInt(x, y, columnEdges[column + 1] - x, rowEdges[row + 1] - y));
                }
            }

            return tiles.ToArray();
        }

        /// <summary>
        /// RGBA32 の画素（行 0 が下）から表示用テクスチャを作る（mip なし・Clamp）。
        /// </summary>
        /// <param name="maxSize">テクスチャ 1 枚の幅・高さの上限（通常は SystemInfo.maxTextureSize）。</param>
        public static PreviewTexture Create(int width, int height, byte[] pixels, bool isLinear, PreviewFilter filter, int faceCount, int maxSize)
        {
            RectInt[] rects = ComputeTiles(width, height, faceCount, maxSize);
            Tile[] tiles = new Tile[rects.Length];
            for (int i = 0; i < rects.Length; i++)
            {
                byte[] tilePixels = rects.Length == 1 ? pixels : CopyRegion(pixels, width, rects[i]);
                tiles[i] = new Tile(CreateTexture(rects[i].width, rects[i].height, tilePixels, isLinear, filter), rects[i]);
            }

            return new PreviewTexture(width, height, tiles);
        }

        public void SetFilter(FilterMode filterMode)
        {
            foreach (Tile tile in _tiles)
            {
                tile.Texture.filterMode = filterMode;
            }
        }

        public void Destroy()
        {
            foreach (Tile tile in _tiles)
            {
                if (tile.Texture != null)
                {
                    Object.DestroyImmediate(tile.Texture);
                }
            }
        }

        /// <summary>直前の区切りから <paramref name="end"/> までを、上限以下の区間に分けて区切りを足す。</summary>
        private static void AddEdges(List<int> edges, int end, int maxSize)
        {
            int start = edges[edges.Count - 1];
            while (end - start > maxSize)
            {
                start += maxSize;
                edges.Add(start);
            }

            if (end > start)
            {
                edges.Add(end);
            }
        }

        private static byte[] CopyRegion(byte[] pixels, int width, RectInt rect)
        {
            int rowBytes = rect.width * 4;
            byte[] region = new byte[rowBytes * rect.height];
            for (int row = 0; row < rect.height; row++)
            {
                int sourceOffset = ((((rect.y + row) * width) + rect.x) * 4);
                Buffer.BlockCopy(pixels, sourceOffset, region, row * rowBytes, rowBytes);
            }

            return region;
        }

        private static Texture2D CreateTexture(int width, int height, byte[] pixels, bool isLinear, PreviewFilter filter)
        {
            Texture2D texture = new Texture2D(width, height, TextureFormat.RGBA32, false, isLinear)
            {
                name = TextureName,
                hideFlags = HideFlags.HideAndDontSave,
                filterMode = filter == PreviewFilter.Point ? FilterMode.Point : FilterMode.Bilinear,
                wrapMode = TextureWrapMode.Clamp,
            };
            texture.SetPixelData(pixels, 0);
            texture.Apply(false, false);
            return texture;
        }

        /// <summary>表示用テクスチャ 1 枚と、画像の中での範囲（画像座標。左下が原点）。</summary>
        public readonly struct Tile
        {
            public Tile(Texture2D texture, RectInt rect)
            {
                Texture = texture;
                Rect = rect;
            }

            public Texture2D Texture { get; }

            public RectInt Rect { get; }
        }
    }
}
