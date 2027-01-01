#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LoogaSoft.Instancing;
using LoogaSoft.NativeMemory;
using LoogaSoft.Terrain.Geology;
using Unity.Collections;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// The mask of the ground around kit rocks: 255 at the rock, 0 at the end of the band. It runs on a worker thread.
    /// </summary>
    internal static class RockGroundMask
    {
        // Rock lower than this above the ground gets no band, and rock that starts higher does not stand on the ground.
        private const float LeastRock = 0.4f;
        private const float HighestFoot = 1.5f;
        // The slope of the ground near a rock is measured over at least this distance, in meters.
        private const float LeastSlopeDistance = 4f;
        // Smaller changes of a texel do not count. The rounding of the ground heights is in this range.
        private const int LeastChange = 6;
        // Cells of the map of the rock heights, in mask texels.
        private const int HeightCell = 8;
        // The second noise octave: its share and its frequency.
        private const float FineShare = 0.35f;
        private const float FineFrequency = 2.7f;

        internal struct Grid
        {
            public Vector2 Start;
            public float Texel;
            public int Width;
            public int Depth;

            public bool Equals(Grid other) => Start == other.Start && Width == other.Width && Depth == other.Depth &&
                Mathf.Approximately(Texel, other.Texel);
        }

        internal struct Band
        {
            // At low and at tall rock.
            public Vector2 Width;
            public float TallRock;
            public float Core;
            public float Variation;
            public float VariationSize;
            // Width factors where the ground rises (x) and falls (y) away from the rock at the full slope (tangent).
            public Vector2 SlopeWidth;
            public float FullSlope;

            public float Reach =>
                Mathf.Max(Width.x, Width.y) * (1f + Variation) * Mathf.Max(Mathf.Max(1f, SlopeWidth.x), SlopeWidth.y);
        }

        internal struct Seed
        {
            public int Cell;
            // Height of the rock above the ground.
            public float Height;
        }

        // The rocks of one wall or formation, copied for the worker.
        internal sealed class Rocks
        {
            public readonly List<(Vector3[] Corners, InstanceSet.Placement[] Placements)> Entries = new();
            // The texels where the rocks stand on the ground. Null until the worker finds them.
            public List<Seed> Seeds;
        }

        /// <summary>Copies the rocks of an output for a worker. Main thread.</summary>
        internal static Rocks Copy(RockKitOutput output)
        {
            var rocks = new Rocks();
            foreach (KeyValuePair<GameObject, List<InstanceSet.Placement>> pair in output.Placements)
            {
                List<CliffWallKitPiece> piece = CliffWallKitPiece.Read(new List<GameObject> { pair.Key });
                if (piece.Count > 0) rocks.Entries.Add((piece[0].Corners, pair.Value.ToArray()));
            }
            return rocks;
        }

        /// <param name="heights">Ground height of each texel. The build reads the texels of the refresh area again.</param>
        /// <returns>The texels. The caller disposes them.</returns>
        internal static LoogaArray<byte> Build(List<Rocks> all, Grid grid, Band band, NativeArray<float> heights, Rect? refresh,
            TerrainHeightSampler ground)
        {
            FindMissingSeeds(all, grid, ground);
            if (refresh.HasValue) ReadHeights(heights, grid, refresh.Value, ground);
            return Fill(all, grid, band, heights);
        }

        /// <summary>
        /// Finds the seeds of all rocks that have none, on all cores. Each group of rocks is independent, and the ground is
        /// only read. Worker thread.
        /// </summary>
        internal static void FindMissingSeeds(List<Rocks> all, Grid grid, TerrainHeightSampler ground)
        {
            Parallel.ForEach(all, rocks => rocks.Seeds ??= FindSeeds(rocks, grid, ground));
        }

        private static void ReadHeights(NativeArray<float> heights, Grid grid, Rect area, TerrainHeightSampler ground)
        {
            int x0 = Mathf.Max(0, Mathf.FloorToInt((area.xMin - grid.Start.x) / grid.Texel));
            int x1 = Mathf.Min(grid.Width - 1, Mathf.CeilToInt((area.xMax - grid.Start.x) / grid.Texel));
            int y0 = Mathf.Max(0, Mathf.FloorToInt((area.yMin - grid.Start.y) / grid.Texel));
            int y1 = Mathf.Min(grid.Depth - 1, Mathf.CeilToInt((area.yMax - grid.Start.y) / grid.Texel));
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    if (ground.TrySampleHeight(grid.Start.x + (x + 0.5f) * grid.Texel,
                            grid.Start.y + (y + 0.5f) * grid.Texel, out float height))
                    {
                        heights[x + y * grid.Width] = height;
                    }
                }
            }
        }

        /// <summary>World area of the texels that differ. Returns false when no texel differs enough.</summary>
        internal static bool Changed(ReadOnlySpan<byte> old, ReadOnlySpan<byte> texels, Grid grid, out Rect region)
        {
            int x0 = int.MaxValue;
            int y0 = int.MaxValue;
            int x1 = -1;
            int y1 = -1;
            for (int index = 0; index < texels.Length; index++)
            {
                if (Mathf.Abs(old[index] - texels[index]) <= LeastChange) continue;
                int x = index % grid.Width;
                int y = index / grid.Width;
                x0 = Mathf.Min(x0, x);
                x1 = Mathf.Max(x1, x);
                y0 = Mathf.Min(y0, y);
                y1 = Mathf.Max(y1, y);
            }
            // One texel more on each side for the filter.
            region = Rect.MinMaxRect(grid.Start.x + (x0 - 1) * grid.Texel, grid.Start.y + (y0 - 1) * grid.Texel,
                grid.Start.x + (x1 + 2) * grid.Texel, grid.Start.y + (y1 + 2) * grid.Texel);
            return x1 >= 0;
        }

        #region Footprints
        internal static List<Seed> FindSeeds(Rocks rocks, Grid grid, TerrainHeightSampler ground)
        {
            var seeds = new List<Seed>();
            float[] low = Array.Empty<float>();
            float[] high = Array.Empty<float>();
            Vector3[] points = Array.Empty<Vector3>();
            foreach ((Vector3[] corners, InstanceSet.Placement[] placements) in rocks.Entries)
            {
                if (points.Length < corners.Length) points = new Vector3[corners.Length];
                foreach (InstanceSet.Placement placement in placements)
                {
                    Rect rect = Transform(corners, placement, grid, points);
                    int x0 = Mathf.Max(0, Mathf.CeilToInt(rect.xMin));
                    int y0 = Mathf.Max(0, Mathf.CeilToInt(rect.yMin));
                    int columns = Mathf.Min(grid.Width - 1, Mathf.FloorToInt(rect.xMax)) - x0 + 1;
                    int rows = Mathf.Min(grid.Depth - 1, Mathf.FloorToInt(rect.yMax)) - y0 + 1;
                    if (columns <= 0 || rows <= 0) continue;

                    int cells = columns * rows;
                    if (low.Length < cells)
                    {
                        low = new float[cells];
                        high = new float[cells];
                    }
                    Array.Fill(low, float.MaxValue, 0, cells);
                    Array.Fill(high, float.MinValue, 0, cells);
                    for (int index = 0; index + 2 < corners.Length; index += 3)
                    {
                        Rasterize(points[index], points[index + 1], points[index + 2], x0, y0, columns, rows, low, high);
                    }
                    for (int cell = 0; cell < cells; cell++)
                    {
                        if (high[cell] < low[cell]) continue;
                        int x = x0 + cell % columns;
                        int y = y0 + cell / columns;
                        if (!ground.TrySampleHeight(grid.Start.x + (x + 0.5f) * grid.Texel,
                                grid.Start.y + (y + 0.5f) * grid.Texel, out float height)) continue;
                        if (high[cell] < height + LeastRock || low[cell] > height + HighestFoot) continue;
                        seeds.Add(new Seed { Cell = x + y * grid.Width, Height = high[cell] - height });
                    }
                }
            }
            return seeds;
        }

        // Moves the triangle corners to the grid: X and Z in texels, with the center of texel 0 at 0, and Y in meters.
        // Returns the area of the rock on the grid.
        private static Rect Transform(Vector3[] corners, InstanceSet.Placement placement, Grid grid, Vector3[] points)
        {
            Quaternion rotation = Quaternion.Euler(placement.EulerAngles);
            float left = float.MaxValue;
            float right = float.MinValue;
            float front = float.MaxValue;
            float back = float.MinValue;
            for (int index = 0; index < corners.Length; index++)
            {
                Vector3 point = placement.Position + rotation * Vector3.Scale(corners[index], placement.Scale);
                point.x = (point.x - grid.Start.x) / grid.Texel - 0.5f;
                point.z = (point.z - grid.Start.y) / grid.Texel - 0.5f;
                points[index] = point;
                left = Mathf.Min(left, point.x);
                right = Mathf.Max(right, point.x);
                front = Mathf.Min(front, point.z);
                back = Mathf.Max(back, point.z);
            }
            return Rect.MinMaxRect(left, front, right, back);
        }

        // Lowest and highest surface of a triangle in each cell.
        private static void Rasterize(Vector3 a, Vector3 b, Vector3 c, int startX, int startY, int columns, int rows,
            float[] low, float[] high)
        {
            float area = (b.x - a.x) * (c.z - a.z) - (c.x - a.x) * (b.z - a.z);
            if (Mathf.Abs(area) < 1e-6f) return;
            int x0 = Mathf.Max(startX, Mathf.CeilToInt(Mathf.Min(a.x, Mathf.Min(b.x, c.x))));
            int x1 = Mathf.Min(startX + columns - 1, Mathf.FloorToInt(Mathf.Max(a.x, Mathf.Max(b.x, c.x))));
            int y0 = Mathf.Max(startY, Mathf.CeilToInt(Mathf.Min(a.z, Mathf.Min(b.z, c.z))));
            int y1 = Mathf.Min(startY + rows - 1, Mathf.FloorToInt(Mathf.Max(a.z, Mathf.Max(b.z, c.z))));
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    float weightA = ((b.x - x) * (c.z - y) - (c.x - x) * (b.z - y)) / area;
                    float weightB = ((c.x - x) * (a.z - y) - (a.x - x) * (c.z - y)) / area;
                    float weightC = 1f - weightA - weightB;
                    if (weightA < 0f || weightB < 0f || weightC < 0f) continue;
                    float height = a.y * weightA + b.y * weightB + c.y * weightC;
                    int cell = x - startX + (y - startY) * columns;
                    low[cell] = Mathf.Min(low[cell], height);
                    high[cell] = Mathf.Max(high[cell], height);
                }
            }
        }
        #endregion

        #region Band
        // The weight of the band from the distance to the nearest rock. The arrays have millions of values, so they are
        // not script arrays: each build would make the script heap grow for good.
        private static LoogaArray<byte> Fill(List<Rocks> all, Grid grid, Band band, NativeArray<float> ground)
        {
            int count = grid.Width * grid.Depth;
            int wide = grid.Width / HeightCell + 2;
            var heights = new float[wide * (grid.Depth / HeightCell + 2)];
            using var nearest = new LoogaArray<int>("Rock ground nearest");
            nearest.Resize(count);
            nearest.AsSpan().Fill(-1);
            foreach (Rocks rocks in all)
            {
                foreach (Seed seed in rocks.Seeds)
                {
                    nearest[seed.Cell] = seed.Cell;
                    int cell = seed.Cell % grid.Width / HeightCell + seed.Cell / grid.Width / HeightCell * wide;
                    heights[cell] = Mathf.Max(heights[cell], seed.Height);
                }
            }
            FindNearest(nearest.AsSpan(), grid.Width, grid.Depth);

            var texels = new LoogaArray<byte>("Rock ground mask");
            texels.Resize(count);
            float reach = band.Reach;
            Parallel.For(0, grid.Depth, y =>
            {
                for (int x = 0; x < grid.Width; x++)
                {
                    int seed = nearest[x + y * grid.Width];
                    if (seed < 0) continue;
                    float distance = Mathf.Sqrt(Square(seed, grid.Width, x, y)) * grid.Texel;
                    if (distance > reach) continue;

                    float height = HeightNear(heights, wide, seed % grid.Width, seed / grid.Width, HeightCell);
                    float width = Mathf.Lerp(band.Width.x, band.Width.y, Mathf.Clamp01(height / band.TallRock));
                    width *= 1f + band.Variation * (2f * Noise(grid, band.VariationSize, x, y) - 1f);
                    width *= SlopeFactor(ground[seed] - ground[x + y * grid.Width], distance, band);
                    float share = Mathf.Clamp01((width - distance) / Mathf.Max(0.1f, width * (1f - band.Core)));
                    texels[x + y * grid.Width] = (byte)Mathf.RoundToInt(255f * share * share * (3f - 2f * share));
                }
            });
            return texels;
        }

        // Loose stones roll down, so the band is wide below a rock and narrow above it.
        private static float SlopeFactor(float drop, float distance, Band band)
        {
            float slope = drop / Mathf.Max(LeastSlopeDistance, distance) / Mathf.Max(0.01f, band.FullSlope);
            return slope >= 0f
                ? Mathf.Lerp(1f, band.SlopeWidth.y, Mathf.Clamp01(slope))
                : Mathf.Lerp(1f, band.SlopeWidth.x, Mathf.Clamp01(-slope));
        }

        private static float Noise(Grid grid, float size, int x, int y)
        {
            float worldX = (grid.Start.x + x * grid.Texel) / size;
            float worldZ = (grid.Start.y + y * grid.Texel) / size;
            float noise = (1f - FineShare) * Mathf.PerlinNoise(worldX, worldZ) +
                FineShare * Mathf.PerlinNoise(worldX * FineFrequency + 37.7f, worldZ * FineFrequency + 11.3f);
            // Perlin noise stays near its middle, so the range is stretched.
            return Mathf.Clamp01((noise - 0.2f) / 0.6f);
        }

        // The largest rock heights of the cells around a texel, with a smooth change between the cells.
        internal static float HeightNear(float[] heights, int wide, int x, int y, int cellSize)
        {
            float cellX = Mathf.Max(0f, (float)x / cellSize - 0.5f);
            float cellY = Mathf.Max(0f, (float)y / cellSize - 0.5f);
            int left = (int)cellX;
            int bottom = (int)cellY;
            int cell = left + bottom * wide;
            int above = cell + wide;
            return Mathf.Lerp(Mathf.Lerp(heights[cell], heights[cell + 1], cellX - left),
                Mathf.Lerp(heights[above], heights[above + 1], cellX - left), cellY - bottom);
        }

        // Two passes over the grid give each texel the nearest seed, close enough for a soft band.
        internal static void FindNearest(Span<int> nearest, int width, int depth)
        {
            for (int y = 0; y < depth; y++)
            {
                for (int x = 0; x < width; x++)
                {
                    Take(nearest, width, depth, x, y, -1, 0);
                    Take(nearest, width, depth, x, y, 0, -1);
                    Take(nearest, width, depth, x, y, -1, -1);
                    Take(nearest, width, depth, x, y, 1, -1);
                }
                for (int x = width - 1; x >= 0; x--) Take(nearest, width, depth, x, y, 1, 0);
            }
            for (int y = depth - 1; y >= 0; y--)
            {
                for (int x = width - 1; x >= 0; x--)
                {
                    Take(nearest, width, depth, x, y, 1, 0);
                    Take(nearest, width, depth, x, y, 0, 1);
                    Take(nearest, width, depth, x, y, 1, 1);
                    Take(nearest, width, depth, x, y, -1, 1);
                }
                for (int x = 0; x < width; x++) Take(nearest, width, depth, x, y, -1, 0);
            }
        }

        private static void Take(Span<int> nearest, int width, int depth, int x, int y, int offsetX, int offsetY)
        {
            int nearX = x + offsetX;
            int nearY = y + offsetY;
            if (nearX < 0 || nearY < 0 || nearX >= width || nearY >= depth) return;
            int seed = nearest[nearX + nearY * width];
            if (seed < 0) return;
            int own = nearest[x + y * width];
            if (own >= 0 && Square(own, width, x, y) <= Square(seed, width, x, y)) return;
            nearest[x + y * width] = seed;
        }

        private static int Square(int seed, int width, int x, int y)
        {
            int distanceX = seed % width - x;
            int distanceY = seed / width - y;
            return distanceX * distanceX + distanceY * distanceY;
        }
        #endregion
    }
}
#endif
