using UnityEngine;

namespace LoogaSoft.Terrain.Surface
{
    /// <summary>
    /// Layout of a tiled world color map. Each 1 km world cell with a color has one slice of a texture array.
    /// A slice has 992 texels across its cell and a border of 16 texels from the neighbour cells.
    /// The border keeps the filtering and the first mip levels free of seams at the cell edges.
    /// </summary>
    public static class GroundColorTiles
    {
        /// <summary>Cell size in meters. The cell edges are at multiples of this size.</summary>
        public const float CellSize = 1000f;
        /// <summary>Texels across one cell.</summary>
        public const int CellTexels = 992;
        /// <summary>Texels from the neighbour cells on each side of a slice.</summary>
        public const int Border = 16;
        /// <summary>Texels across one slice. A power of two keeps BC7 compression with mip levels.</summary>
        public const int SliceSize = CellTexels + 2 * Border;
        /// <summary>Mip levels of a slice, down to one texel.</summary>
        public const int MipCount = 11;
        /// <summary>Texel size in meters.</summary>
        public const float TexelSize = CellSize / CellTexels;

        /// <summary>World area of the slice of a cell, with its border: minimum X and Z, width and depth.</summary>
        public static Rect SliceArea(Vector2Int cell)
        {
            float border = Border * TexelSize;
            float size = SliceSize * TexelSize;
            return new Rect(cell.x * CellSize - border, cell.y * CellSize - border, size, size);
        }

        /// <summary>
        /// Creates the slice index of the cells. It has one texel for each cell in the bounds of the cells. Each texel
        /// holds the slice number of its cell, or -1 when the cell has no slice. The shaders load it without filtering.
        /// </summary>
        /// <param name="cells">The cells in slice order.</param>
        /// <param name="minimum">The cell of texel (0, 0).</param>
        public static Texture2D CreateIndex(Vector2Int[] cells, out Vector2Int minimum)
        {
            minimum = cells[0];
            Vector2Int maximum = cells[0];
            foreach (Vector2Int cell in cells)
            {
                minimum = Vector2Int.Min(minimum, cell);
                maximum = Vector2Int.Max(maximum, cell);
            }
            int width = maximum.x - minimum.x + 1;
            int depth = maximum.y - minimum.y + 1;
            var slices = new float[width * depth];
            for (int index = 0; index < slices.Length; index++)
            {
                slices[index] = -1f;
            }
            for (int slice = 0; slice < cells.Length; slice++)
            {
                slices[(cells[slice].y - minimum.y) * width + cells[slice].x - minimum.x] = slice;
            }
            var texture = new Texture2D(width, depth, TextureFormat.RFloat, false, true)
            {
                name = "Ground Color Tile Index", filterMode = FilterMode.Point, wrapMode = TextureWrapMode.Clamp
            };
            texture.SetPixelData(slices, 0);
            texture.Apply(false, false);
            return texture;
        }
    }
}
