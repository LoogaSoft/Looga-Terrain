#if UNITY_EDITOR
using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LoogaSoft.Terrain.Geology;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// The height in metres that the ground rises around rocks and placed objects, in square chunks with one node for
    /// each metre. Chunks without a rise do not exist. The build runs on a worker thread.
    /// </summary>
    internal sealed class GroundRiseMap
    {
        internal const int ChunkSize = 128;
        internal const int Nodes = ChunkSize + 1;

        // Ground around a chunk that can change it. It holds the widest band and whole cells of the rock height map.
        private const int Margin = 32;
        private const int HeightCell = 8;
        // The ground does not rise past this share of the rock height.
        private const float LargestShare = 0.6f;
        // Smaller changes of a chunk keep the old chunk, in metres. The rounding of the ground heights is in this range.
        private const float LeastChange = 0.03f;
        // Smaller rises are left out, in metres.
        private const float LeastRise = 0.005f;
        // The second noise octave: its share and its frequency.
        private const float FineShare = 0.35f;
        private const float FineFrequency = 2.7f;

        /// <summary>The rise at rocks, at low and at tall rock (x and y).</summary>
        internal struct RockBand
        {
            public Vector2 Height;
            public Vector2 Width;
            public float TallRock;
            public float Profile;
            public float Variation;
            public float VariationSize;

            public float Reach => Mathf.Min(Margin - 2f * HeightCell, Mathf.Max(Width.x, Width.y) * (1f + Variation));
        }

        /// <summary>The rise around one placed object: full inside the radius and zero at the width past it.</summary>
        internal struct Disc
        {
            public Vector2 Center;
            public float Radius;
            public float Height;
            public float Width;

            public float Reach => Radius + Width;
        }

        /// <summary>The chunks that differ from the map of the last build.</summary>
        internal sealed class Result
        {
            // A null array removes the chunk.
            public readonly Dictionary<Vector2Int, float[]> Changed = new();
            public Rect? Region;
        }

        private readonly Dictionary<Vector2Int, float[]> _chunks = new();

        internal IReadOnlyDictionary<Vector2Int, float[]> Chunks => _chunks;

        /// <summary>The grid of the rock footprints: one cell for each metre around the world origin.</summary>
        internal static RockGroundMask.Grid FootprintGrid => new()
        {
            Start = Vector2.one * -Half, Texel = 1f, Width = 2 * Half, Depth = 2 * Half
        };

        private const int Half = 16384;

        internal static Rect ChunkRect(Vector2Int key) =>
            new(key.x * ChunkSize, key.y * ChunkSize, ChunkSize, ChunkSize);

        /// <summary>A value that changes when a node changes.</summary>
        internal static int Hash(float[] nodes)
        {
            unchecked
            {
                int hash = 17;
                foreach (float node in nodes) hash = hash * 31 + node.GetHashCode();
                return hash;
            }
        }

        /// <summary>Takes the chunks of a build. Main thread.</summary>
        internal void Take(Result result)
        {
            foreach (KeyValuePair<Vector2Int, float[]> pair in result.Changed)
            {
                if (pair.Value == null) _chunks.Remove(pair.Key);
                else _chunks[pair.Key] = pair.Value;
            }
        }

        /// <summary>The rise at a world XZ point in metres.</summary>
        internal float Sample(float x, float z)
        {
            var key = new Vector2Int(Mathf.FloorToInt(x / ChunkSize), Mathf.FloorToInt(z / ChunkSize));
            if (!_chunks.TryGetValue(key, out float[] chunk)) return 0f;
            float localX = x - key.x * ChunkSize;
            float localZ = z - key.y * ChunkSize;
            int column = Mathf.Clamp((int)localX, 0, ChunkSize - 1);
            int row = Mathf.Clamp((int)localZ, 0, ChunkSize - 1);
            int node = column + row * Nodes;
            return Mathf.Lerp(Mathf.Lerp(chunk[node], chunk[node + 1], localX - column),
                Mathf.Lerp(chunk[node + Nodes], chunk[node + Nodes + 1], localX - column), localZ - row);
        }

        /// <summary>Compares a build of all sources with the chunks. The chunks do not change during the build.</summary>
        internal Result Build(List<RockGroundMask.Rocks> rocks, List<Disc> discs, RockBand band,
            TerrainHeightSampler ground)
        {
            RockGroundMask.Grid grid = FootprintGrid;
            var seeds = new Dictionary<Vector2Int, List<Vector3>>();
            foreach (RockGroundMask.Rocks source in rocks)
            {
                source.Seeds ??= RockGroundMask.FindSeeds(source, grid, ground);
                foreach (RockGroundMask.Seed seed in source.Seeds)
                {
                    int x = seed.Cell % grid.Width - Half;
                    int z = seed.Cell / grid.Width - Half;
                    Add(seeds, new Vector2Int(FloorChunk(x), FloorChunk(z)), new Vector3(x, seed.Height, z));
                }
            }
            var near = new Dictionary<Vector2Int, List<Disc>>();
            foreach (Disc disc in discs)
            {
                int x0 = Mathf.FloorToInt((disc.Center.x - disc.Reach) / ChunkSize);
                int x1 = Mathf.FloorToInt((disc.Center.x + disc.Reach) / ChunkSize);
                int z0 = Mathf.FloorToInt((disc.Center.y - disc.Reach) / ChunkSize);
                int z1 = Mathf.FloorToInt((disc.Center.y + disc.Reach) / ChunkSize);
                for (int z = z0; z <= z1; z++)
                {
                    for (int x = x0; x <= x1; x++) Add(near, new Vector2Int(x, z), disc);
                }
            }

            var keys = new HashSet<Vector2Int>(_chunks.Keys);
            keys.UnionWith(near.Keys);
            foreach (Vector2Int key in seeds.Keys)
            {
                for (int z = -1; z <= 1; z++)
                {
                    for (int x = -1; x <= 1; x++) keys.Add(key + new Vector2Int(x, z));
                }
            }
            var list = new List<Vector2Int>(keys);
            var built = new float[list.Count][];
            Parallel.For(0, list.Count, index =>
            {
                near.TryGetValue(list[index], out List<Disc> chunkDiscs);
                built[index] = BuildChunk(list[index], seeds, chunkDiscs, band);
            });

            var result = new Result();
            for (int index = 0; index < list.Count; index++)
            {
                _chunks.TryGetValue(list[index], out float[] old);
                if (Same(old, built[index])) continue;
                result.Changed.Add(list[index], built[index]);
                Rect rect = ChunkRect(list[index]);
                result.Region = !result.Region.HasValue ? rect : Rect.MinMaxRect(
                    Mathf.Min(result.Region.Value.xMin, rect.xMin), Mathf.Min(result.Region.Value.yMin, rect.yMin),
                    Mathf.Max(result.Region.Value.xMax, rect.xMax), Mathf.Max(result.Region.Value.yMax, rect.yMax));
            }
            return result;
        }

        // The nodes of a chunk, or null when the ground does not rise there.
        private static float[] BuildChunk(Vector2Int key, Dictionary<Vector2Int, List<Vector3>> seeds, List<Disc> discs,
            RockBand band)
        {
            var nodes = new float[Nodes * Nodes];
            bool any = AddRocks(key, seeds, band, nodes);
            any |= AddDiscs(key, discs, nodes);
            return any ? nodes : null;
        }

        private static bool AddRocks(Vector2Int key, Dictionary<Vector2Int, List<Vector3>> seeds, RockBand band,
            float[] nodes)
        {
            int size = Nodes + 2 * Margin;
            int startX = key.x * ChunkSize - Margin;
            int startZ = key.y * ChunkSize - Margin;
            int[] nearest = null;
            float[] heights = null;
            int wide = size / HeightCell + 2;
            for (int z = -1; z <= 1; z++)
            {
                for (int x = -1; x <= 1; x++)
                {
                    if (!seeds.TryGetValue(key + new Vector2Int(x, z), out List<Vector3> list)) continue;
                    foreach (Vector3 seed in list)
                    {
                        int column = (int)seed.x - startX;
                        int row = (int)seed.z - startZ;
                        if (column < 0 || row < 0 || column >= size || row >= size) continue;
                        if (nearest == null)
                        {
                            nearest = new int[size * size];
                            Array.Fill(nearest, -1);
                            heights = new float[wide * wide];
                        }
                        nearest[column + row * size] = column + row * size;
                        // The window starts at a whole cell, so the cells of two chunks are the same.
                        int cell = column / HeightCell + row / HeightCell * wide;
                        heights[cell] = Mathf.Max(heights[cell], seed.y);
                    }
                }
            }
            if (nearest == null) return false;

            RockGroundMask.FindNearest(nearest, size, size);
            bool any = false;
            float reach = band.Reach;
            for (int row = 0; row < Nodes; row++)
            {
                for (int column = 0; column < Nodes; column++)
                {
                    int x = column + Margin;
                    int z = row + Margin;
                    int seed = nearest[x + z * size];
                    if (seed < 0) continue;
                    int seedX = seed % size;
                    int seedZ = seed / size;
                    float distance = Mathf.Max(0f, Mathf.Sqrt((x - seedX) * (x - seedX) + (z - seedZ) * (z - seedZ)) - 0.5f);
                    if (distance > reach) continue;

                    float rock = RockGroundMask.HeightNear(heights, wide, seedX, seedZ, HeightCell);
                    float tall = Mathf.Clamp01(rock / band.TallRock);
                    float change = 1f + band.Variation * (2f * Noise(startX + x, startZ + z, band.VariationSize) - 1f);
                    float width = Mathf.Min(reach, Mathf.Lerp(band.Width.x, band.Width.y, tall) * change);
                    float height = Mathf.Min(Mathf.Lerp(band.Height.x, band.Height.y, tall) * change, LargestShare * rock);
                    float rise = height * Mathf.Pow(1f - Mathf.Clamp01(distance / Mathf.Max(0.1f, width)), band.Profile);
                    if (rise < LeastRise) continue;
                    nodes[column + row * Nodes] = rise;
                    any = true;
                }
            }
            return any;
        }

        private static bool AddDiscs(Vector2Int key, List<Disc> discs, float[] nodes)
        {
            if (discs == null) return false;
            bool any = false;
            foreach (Disc disc in discs)
            {
                float x = disc.Center.x - key.x * ChunkSize;
                float z = disc.Center.y - key.y * ChunkSize;
                int x0 = Mathf.Max(0, Mathf.CeilToInt(x - disc.Reach));
                int x1 = Mathf.Min(Nodes - 1, Mathf.FloorToInt(x + disc.Reach));
                int z0 = Mathf.Max(0, Mathf.CeilToInt(z - disc.Reach));
                int z1 = Mathf.Min(Nodes - 1, Mathf.FloorToInt(z + disc.Reach));
                for (int row = z0; row <= z1; row++)
                {
                    for (int column = x0; column <= x1; column++)
                    {
                        float distance = Mathf.Sqrt((column - x) * (column - x) + (row - z) * (row - z)) - disc.Radius;
                        float share = 1f - Mathf.Clamp01(distance / Mathf.Max(0.1f, disc.Width));
                        // A soft foot and a soft top, so a trunk stands on a smooth mound.
                        float rise = disc.Height * share * share * (3f - 2f * share);
                        if (rise < LeastRise) continue;
                        int node = column + row * Nodes;
                        nodes[node] = Mathf.Max(nodes[node], rise);
                        any = true;
                    }
                }
            }
            return any;
        }

        private static float Noise(float x, float z, float size)
        {
            float noise = (1f - FineShare) * Mathf.PerlinNoise(x / size, z / size) +
                FineShare * Mathf.PerlinNoise(x / size * FineFrequency + 37.7f, z / size * FineFrequency + 11.3f);
            return Mathf.Clamp01((noise - 0.2f) / 0.6f);
        }

        private static bool Same(float[] a, float[] b)
        {
            if (a == null || b == null) return a == b;
            for (int index = 0; index < a.Length; index++)
            {
                if (Mathf.Abs(a[index] - b[index]) > LeastChange) return false;
            }
            return true;
        }

        private static void Add<T>(Dictionary<Vector2Int, List<T>> lists, Vector2Int key, T value)
        {
            if (!lists.TryGetValue(key, out List<T> list))
            {
                list = new List<T>();
                lists.Add(key, list);
            }
            list.Add(value);
        }

        private static int FloorChunk(int value) => Mathf.FloorToInt((float)value / ChunkSize);
    }
}
#endif
