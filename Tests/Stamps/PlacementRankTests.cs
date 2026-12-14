using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Terrain.Stamps.Editor;
using NUnit.Framework;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    public sealed class PlacementRankTests
    {
        private static readonly float[] Shares = { 0.002f, 0.01f, 0.05f, 0.1f, 0.25f, 0.5f, 0.75f, 1f };

        [Test]
        public void BuildIsADeterministicPermutation()
        {
            ushort[] a = PlacementRanksBuilder.Build(32, 7);
            ushort[] b = PlacementRanksBuilder.Build(32, 7);
            CollectionAssert.AreEqual(a, b);
            AssertPermutation(a);
        }

        [Test]
        public void StoredMapEqualsABuild()
        {
            Texture2D map = PlacementRanksBuilder.Load();
            Assert.IsNotNull(map, "The stored rank map is missing.");
            Assert.AreEqual(PlacementRanksBuilder.Size, map.width);
            Assert.AreEqual(TextureFormat.R16, map.format);
            ushort[] stored = map.GetPixelData<ushort>(0).ToArray();
            CollectionAssert.AreEqual(PlacementRanksBuilder.Build(PlacementRanksBuilder.Size, PlacementRanksBuilder.StoredSeed), stored);
        }

        [Test]
        public void EachRankThresholdIsEvenlySpaced()
        {
            Texture2D map = PlacementRanksBuilder.Load();
            Assert.IsNotNull(map, "The stored rank map is missing.");
            ushort[] ranks = map.GetPixelData<ushort>(0).ToArray();
            int size = map.width;
            AssertPermutation(ranks);

            var report = new List<string>();
            foreach (float share in Shares)
            {
                int count = Mathf.Max(2, Mathf.RoundToInt(share * ranks.Length));
                float spacing = size / Mathf.Sqrt(count);
                float[] nearest = NearestDistances(ranks, size, count);
                float minimum = nearest[0] / spacing;
                float percentile = nearest[nearest.Length / 100] / spacing;
                float mean = nearest.Average() / spacing;
                report.Add($"{share:F3}: min {minimum:F2} p1 {percentile:F2} mean {mean:F2}");
                // White noise gives min 0, p1 0 and mean 0.5. The cells are integer, so the minimum is quantized.
                string message = string.Join(", ", report);
                Assert.GreaterOrEqual(minimum, 0.4f, message);
                Assert.GreaterOrEqual(percentile, 0.5f, message);
                Assert.GreaterOrEqual(mean, 0.65f, message);
            }
            Debug.Log("Placement rank spacing (nearest distance / mean spacing): " + string.Join(", ", report));
        }

        [Test]
        public void TextureKeepsTheRanks()
        {
            ushort[] ranks = PlacementRanksBuilder.Build(16, 3);
            Texture2D map = PlacementRanksBuilder.CreateTexture(ranks, 16);
            try
            {
                CollectionAssert.AreEqual(ranks, map.GetPixelData<ushort>(0).ToArray());
                Assert.AreEqual(FilterMode.Point, map.filterMode);
                Assert.AreEqual(TextureWrapMode.Repeat, map.wrapMode);
            }
            finally
            {
                Object.DestroyImmediate(map);
            }
        }

        private static void AssertPermutation(ushort[] ranks)
        {
            var seen = new bool[ranks.Length];
            foreach (ushort rank in ranks)
            {
                Assert.Less(rank, ranks.Length);
                Assert.IsFalse(seen[rank], $"Rank {rank} is used twice.");
                seen[rank] = true;
            }
        }

        // Sorted nearest toroidal distances between the cells with a rank below count.
        private static float[] NearestDistances(ushort[] ranks, int size, int count)
        {
            var points = new List<Vector2Int>();
            for (int i = 0; i < ranks.Length; i++)
            {
                if (ranks[i] < count) points.Add(new Vector2Int(i % size, i / size));
            }
            int bucket = Mathf.Max(1, Mathf.CeilToInt(size / Mathf.Sqrt(count)));
            int buckets = (size + bucket - 1) / bucket;
            var grid = new List<int>[buckets * buckets];
            for (int i = 0; i < points.Count; i++)
            {
                int key = points[i].y / bucket * buckets + points[i].x / bucket;
                (grid[key] ??= new List<int>()).Add(i);
            }

            var nearest = new float[points.Count];
            for (int i = 0; i < points.Count; i++)
            {
                float best = float.PositiveInfinity;
                int bx = points[i].x / bucket;
                int by = points[i].y / bucket;
                for (int y = -3; y <= 3; y++)
                {
                    for (int x = -3; x <= 3; x++)
                    {
                        List<int> list = grid[((by + y) % buckets + buckets) % buckets * buckets +
                            ((bx + x) % buckets + buckets) % buckets];
                        if (list == null) continue;
                        foreach (int j in list)
                        {
                            if (j == i) continue;
                            best = Mathf.Min(best, Torus(points[i], points[j], size));
                        }
                    }
                }
                nearest[i] = best;
            }
            System.Array.Sort(nearest);
            return nearest;
        }

        private static float Torus(Vector2Int a, Vector2Int b, int size)
        {
            int dx = Mathf.Abs(a.x - b.x);
            int dy = Mathf.Abs(a.y - b.y);
            dx = Mathf.Min(dx, size - dx);
            dy = Mathf.Min(dy, size - dy);
            return Mathf.Sqrt(dx * dx + dy * dy);
        }
    }
}
