using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Builds the rank map of the Blue Noise candidate layout (<see cref="PlacementRanks"/>): a tileable square of ranks
    /// 0..n-1. The ranks come from the void-and-cluster method (Ulichney 1993).
    /// </summary>
    internal static class PlacementRanksBuilder
    {
        /// <summary>Width and height of the stored rank map in cells.</summary>
        internal const int Size = PlacementRanks.Size;

        /// <summary>Seed of the initial pattern of the stored rank map.</summary>
        internal const uint StoredSeed = 1;

        internal const string AssetPath = "Packages/com.loogasoft.loogaterrain/Runtime/Stamps/Resources/" +
            PlacementRanks.ResourceName + ".asset";

        // Gaussian energy as Ulichney: sigma 1.5 cells. The kernel ends at 40 cells (energy below 1e-150), so only the
        // first few dozen ranks of a 256 map see equal voids.
        private const double Sigma = 1.5;
        private const int KernelReach = 40;

        /// <summary>The stored rank map, or null when it is missing.</summary>
        internal static Texture2D Load() => AssetDatabase.LoadAssetAtPath<Texture2D>(AssetPath);

        /// <summary>Builds the rank map with the stored size and seed and writes it to the package. Takes some seconds.</summary>
        [MenuItem("Tools/Looga Terrain/Rebuild Placement Rank Map")]
        internal static void Rebuild()
        {
            ushort[] ranks = Build(Size, StoredSeed);
            Texture2D map = CreateTexture(ranks, Size);
            AssetDatabase.CreateAsset(map, AssetPath);
            AssetDatabase.SaveAssetIfDirty(map);
            Debug.Log($"Looga Terrain: placement rank map written to {AssetPath}.");
        }

        /// <summary>Builds a rank map: ranks[y x size + x] = 0..size^2-1. The same size and seed give the same ranks.</summary>
        internal static ushort[] Build(int size, uint seed)
        {
            int count = size * size;
            using var ranks = new NativeArray<int>(count, Allocator.TempJob);
            new BuildJob { Size = size, Reach = math.min(KernelReach, size / 2 - 1), Seed = seed, Ranks = ranks }.Run();
            var result = new ushort[count];
            for (int i = 0; i < count; i++)
            {
                result[i] = (ushort)ranks[i];
            }
            return result;
        }

        /// <summary>An R16 texture with rank = value x 65535. Point filter and repeat wrap, no mipmaps.</summary>
        internal static Texture2D CreateTexture(ushort[] ranks, int size)
        {
            var map = new Texture2D(size, size, TextureFormat.R16, false, true)
            {
                name = PlacementRanks.ResourceName,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Repeat,
                anisoLevel = 0
            };
            map.SetPixelData(ranks, 0);
            map.Apply(false, false);
            return map;
        }

        [BurstCompile(CompileSynchronously = true, FloatMode = FloatMode.Strict, FloatPrecision = FloatPrecision.Standard)]
        private struct BuildJob : IJob
        {
            public int Size;
            public int Reach;
            public uint Seed;
            public NativeArray<int> Ranks;

            public void Execute()
            {
                int count = Size * Size;
                int width = 2 * Reach + 1;
                var kernel = new NativeArray<double>(width * width, Allocator.Temp);
                for (int y = -Reach; y <= Reach; y++)
                {
                    for (int x = -Reach; x <= Reach; x++)
                    {
                        kernel[(y + Reach) * width + x + Reach] = math.exp(-(x * x + y * y) / (2.0 * Sigma * Sigma));
                    }
                }

                // Initial pattern: 10 % random ones, then swap the tightest cluster into the largest void until stable.
                var pattern = new NativeArray<byte>(count, Allocator.Temp);
                var energy = new NativeArray<double>(count, Allocator.Temp);
                var random = new Unity.Mathematics.Random(math.max(Seed, 1u));
                int initial = math.max(1, count / 10);
                for (int placed = 0; placed < initial;)
                {
                    int index = random.NextInt(count);
                    if (pattern[index] != 0) continue;
                    Toggle(pattern, energy, kernel, index, true);
                    placed++;
                }
                for (int step = 0; step < 4 * count; step++)
                {
                    int cluster = Find(pattern, energy, 1, true);
                    Toggle(pattern, energy, kernel, cluster, false);
                    int largestVoid = Find(pattern, energy, 0, false);
                    Toggle(pattern, energy, kernel, largestVoid, true);
                    if (largestVoid == cluster) break;
                }

                // Phase 1: remove the tightest clusters of the initial pattern. The last removed cell gets rank 0.
                var phasePattern = new NativeArray<byte>(pattern, Allocator.Temp);
                var phaseEnergy = new NativeArray<double>(energy, Allocator.Temp);
                for (int ones = initial; ones > 0; ones--)
                {
                    int cluster = Find(phasePattern, phaseEnergy, 1, true);
                    Toggle(phasePattern, phaseEnergy, kernel, cluster, false);
                    Ranks[cluster] = ones - 1;
                }

                // Phases 2 and 3: fill the largest void. With one kernel for ones and zeros, the tightest cluster of
                // zeros (phase 3) is the largest void of ones, so both phases use the same loop.
                for (int ones = initial; ones < count; ones++)
                {
                    int largestVoid = Find(pattern, energy, 0, false);
                    Toggle(pattern, energy, kernel, largestVoid, true);
                    Ranks[largestVoid] = ones;
                }
            }

            private void Toggle(NativeArray<byte> pattern, NativeArray<double> energy, NativeArray<double> kernel,
                int index, bool set)
            {
                pattern[index] = (byte)(set ? 1 : 0);
                double sign = set ? 1.0 : -1.0;
                int width = 2 * Reach + 1;
                int cx = index % Size;
                int cy = index / Size;
                for (int y = -Reach; y <= Reach; y++)
                {
                    int row = (cy + y + Size) % Size * Size;
                    for (int x = -Reach; x <= Reach; x++)
                    {
                        int column = (cx + x + Size) % Size;
                        energy[row + column] += sign * kernel[(y + Reach) * width + x + Reach];
                    }
                }
            }

            // The cell of the given value with the highest (tightest cluster) or lowest (largest void) energy. Equal
            // energies take the cell with the larger hash, so no scan direction wins.
            private int Find(NativeArray<byte> pattern, NativeArray<double> energy, byte value, bool highest)
            {
                int best = -1;
                double bestEnergy = 0.0;
                for (int i = 0; i < pattern.Length; i++)
                {
                    if (pattern[i] != value) continue;
                    double e = highest ? energy[i] : -energy[i];
                    if (best < 0 || e > bestEnergy || e == bestEnergy && TieHash(i) > TieHash(best))
                    {
                        best = i;
                        bestEnergy = e;
                    }
                }
                return best;
            }

            private uint TieHash(int index) => math.hash(new uint2((uint)index, Seed));
        }
    }
}
