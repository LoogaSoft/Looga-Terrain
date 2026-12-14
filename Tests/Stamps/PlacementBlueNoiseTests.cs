using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // The Blue Noise candidate layout on flat terrains. Each world gets its own stamp with the same settings, so two
    // worlds with other tiles must give the same placements.
    public sealed class PlacementBlueNoiseTests
    {
        private const float Density = 4f;

        private Scene _scene;
        private readonly List<TerrainData> _data = new();
        private readonly List<LoogaStampWorld> _worlds = new();
        private GameObject _prefabA;
        private GameObject _prefabB;

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Assert.Ignore("Placement stamps require compute shaders.");
            }
            Assert.That(PlacementRanks.Map, Is.Not.Null, "The rank map is missing.");
            _scene = EditorSceneManager.NewPreviewScene();
            _prefabA = GameObject.CreatePrimitive(PrimitiveType.Cube);
            _prefabB = GameObject.CreatePrimitive(PrimitiveType.Sphere);
            SceneManager.MoveGameObjectToScene(_prefabA, _scene);
            SceneManager.MoveGameObjectToScene(_prefabB, _scene);
        }

        [TearDown]
        public void TearDown()
        {
            foreach (LoogaStampWorld world in _worlds)
            {
                if (world) world.ReleaseResources();
            }
            _worlds.Clear();
            if (_scene.IsValid()) EditorSceneManager.ClosePreviewScene(_scene);
            foreach (TerrainData data in _data)
            {
                Object.DestroyImmediate(data);
            }
            _data.Clear();
        }

        [Test]
        public void NewStampUsesBlueNoise()
        {
            var stamp = new GameObject("New Stamp").AddComponent<LoogaObjectStamp>();
            try
            {
                Assert.That(stamp.Layout, Is.EqualTo(CandidateLayout.BlueNoise));
            }
            finally
            {
                Object.DestroyImmediate(stamp.gameObject);
            }
        }

        [Test]
        public void TileSeamsMatchOneLargeTerrain()
        {
            LoogaStampWorld small = World("Small tiles", Tile(0f, 0f, 500f), Tile(500f, 0f, 500f), Tile(0f, 500f, 500f),
                Tile(500f, 500f, 500f));
            LoogaStampWorld large = World("Large tile", Tile(0f, 0f, 1000f));
            LoogaObjectStamp smallStamp = AddStamp(small, 0.5f, 0.5f, 7);
            LoogaObjectStamp largeStamp = AddStamp(large, 0.5f, 0.5f, 7);

            List<Vector4> expected = Placements(large, largeStamp);
            List<Vector4> actual = Placements(small, smallStamp);
            Assert.That(expected.Count, Is.GreaterThan(1000));
            AssertSame(actual, expected);
        }

        [Test]
        public void TileOrderDoesNotMatter()
        {
            LoogaStampWorld forward = World("Forward", Tile(0f, 0f, 1000f), Tile(1000f, 0f, 1000f));
            LoogaStampWorld backward = World("Backward", Tile(1000f, 0f, 1000f), Tile(0f, 0f, 1000f));
            AssertSame(Placements(backward, AddStamp(backward, 0.4f, 0.5f, 3)),
                Placements(forward, AddStamp(forward, 0.4f, 0.5f, 3)));
        }

        [Test]
        public void CountFollowsTheWeight()
        {
            LoogaStampWorld world = World("Count", Tile(0f, 0f, 1000f));
            LoogaObjectStamp stamp = AddStamp(world, 1f, 0.5f, 11);
            float cells = 512f * Density * Density;
            foreach (float weight in new[] { 0.1f, 0.3f, 0.75f })
            {
                stamp.SetSpawning(Density, 11, null, 1f, weight, false);
                stamp.SetLayout(CandidateLayout.BlueNoise, 0.5f);
                int count = Placements(world, stamp).Count;
                Assert.That(count, Is.EqualTo(weight * cells).Within(0.03f * weight * cells), $"Weight {weight}");
            }
        }

        [Test]
        public void WeightRaiseOnlyAddsPlacements()
        {
            LoogaStampWorld world = World("Raise", Tile(0f, 0f, 1000f));
            LoogaObjectStamp stamp = AddStamp(world, 0.3f, 0.5f, 5);
            List<Vector4> low = Placements(world, stamp);
            stamp.SetSpawning(Density, 5, null, 1f, 0.6f, false);
            stamp.SetLayout(CandidateLayout.BlueNoise, 0.5f);
            List<Vector4> high = Placements(world, stamp);
            Assert.That(high.Count, Is.GreaterThan(low.Count));
            var keys = new HashSet<Vector2Int>(high.Select(Key));
            Assert.That(low.All(placement => keys.Contains(Key(placement))), Is.True,
                "Each placement at the lower weight stays at the higher weight.");
        }

        [Test]
        public void FullWeightKeepsTheLoosenessGap()
        {
            LoogaStampWorld world = World("Gap", Tile(0f, 0f, 1000f));
            LoogaObjectStamp stamp = AddStamp(world, 1f, 0.5f, 9);
            List<Vector4> placements = Placements(world, stamp);
            double cell = PlacementRanks.CellSize(Density);
            float cells = 512f * Density * Density;
            Assert.That(placements.Count, Is.EqualTo(cells).Within(0.02f * cells), "All cells spawn at full weight.");
            float nearest = NearestDistance(placements, (float)cell);
            Assert.That(nearest, Is.GreaterThanOrEqualTo(0.5f * (float)cell - 0.01f), "Gap = (1 - looseness) x cell");
        }

        [Test]
        public void SeedChangesThePatternAndStaysDeterministic()
        {
            LoogaStampWorld world = World("Seed", Tile(0f, 0f, 1000f));
            LoogaObjectStamp stamp = AddStamp(world, 0.4f, 0.5f, 1);
            List<Vector4> first = Placements(world, stamp);
            AssertSame(Placements(world, stamp), first);
            stamp.SetSpawning(Density, 2, null, 1f, 0.4f, false);
            stamp.SetLayout(CandidateLayout.BlueNoise, 0.5f);
            List<Vector4> other = Placements(world, stamp);
            var keys = new HashSet<Vector2Int>(first.Select(Key));
            int shared = other.Count(placement => keys.Contains(Key(placement)));
            Assert.That(shared, Is.LessThan(0.05f * other.Count), "Another seed gives another pattern.");
        }

        [Test]
        public void RegionUpdateEqualsFullEvaluation()
        {
            LoogaStampWorld world = World("Region", Tile(0f, 0f, 1000f), Tile(1000f, 0f, 1000f), Tile(2000f, 0f, 1000f));
            LoogaObjectStamp stamp = AddStamp(world, 0.5f, 0.5f, 4);
            stamp.transform.position = new Vector3(900f, 0f, 500f);
            stamp.transform.localScale = new Vector3(600f, 100f, 600f);
            stamp.Falloff.SetShape(FalloffShape.Box, Vector2.one, FalloffEasing.Linear);
            world.RebuildPlacements();
            Rect before = stamp.GetCullRect(HeightMapping.MicroVerseParity);
            stamp.transform.position += new Vector3(300f, 0f, 0f);
            Rect after = stamp.GetCullRect(HeightMapping.MicroVerseParity);
            Rect region = Rect.MinMaxRect(Mathf.Min(before.xMin, after.xMin), Mathf.Min(before.yMin, after.yMin),
                Mathf.Max(before.xMax, after.xMax), Mathf.Max(before.yMax, after.yMax));
            world.UpdatePlacementRegion(region, modifier => modifier == stamp);
            StampPlacements full = world.EvaluatePlacements();
            for (int p = 0; p < 2; p++)
            {
                AssertSame(ToList(world.StoredPlacements.Get(stamp, p), p), ToList(full.Get(stamp, p), p));
            }
        }

        private UnityEngine.Terrain Tile(float x, float z, float size)
        {
            var data = new TerrainData { heightmapResolution = 33, alphamapResolution = 64 };
            data.size = new Vector3(size, 200f, size);
            _data.Add(data);
            GameObject tile = UnityEngine.Terrain.CreateTerrainGameObject(data);
            tile.transform.position = new Vector3(x, 0f, z);
            SceneManager.MoveGameObjectToScene(tile, _scene);
            return tile.GetComponent<UnityEngine.Terrain>();
        }

        private LoogaStampWorld World(string name, params UnityEngine.Terrain[] terrains)
        {
            var root = new GameObject(name);
            SceneManager.MoveGameObjectToScene(root, _scene);
            var world = root.AddComponent<LoogaStampWorld>();
            world.SetTerrains(terrains);
            _worlds.Add(world);
            return world;
        }

        private LoogaObjectStamp AddStamp(LoogaStampWorld world, float weight, float looseness, uint seed)
        {
            var stamp = new GameObject("Object Stamp").AddComponent<LoogaObjectStamp>();
            stamp.transform.SetParent(world.transform, false);
            stamp.Falloff.SetShape(FalloffShape.Global, Vector2.one, FalloffEasing.Linear);
            stamp.SetSpawning(Density, seed, null, 1f, weight, false);
            stamp.SetLayout(CandidateLayout.BlueNoise, looseness);
            var a = new ObjectPrototype(_prefabA);
            a.SetPick(true, 0f, Vector2.zero, false);
            var b = new ObjectPrototype(_prefabB);
            b.SetPick(true, 0f, Vector2.zero, false);
            stamp.SetPrototypes(new List<ObjectPrototype> { a, b });
            return stamp;
        }

        // x, z, prototype index and the y rotation sign of each placement of the stamp, sorted by position.
        private static List<Vector4> Placements(LoogaStampWorld world, LoogaObjectStamp stamp)
        {
            StampPlacements placements = world.EvaluatePlacements();
            var list = new List<Vector4>();
            for (int p = 0; p < stamp.Prototypes.Count; p++)
            {
                list.AddRange(ToList(placements.Get(stamp, p), p));
            }
            return Sort(list);
        }

        private static List<Vector4> ToList(IReadOnlyList<StampPlacements.Placement> placements, int prototype)
        {
            var list = new List<Vector4>(placements.Count);
            foreach (StampPlacements.Placement placement in placements)
            {
                list.Add(new Vector4(placement.Position.x, placement.Position.z, prototype, placement.Rotation.y));
            }
            return Sort(list);
        }

        private static List<Vector4> Sort(List<Vector4> list)
        {
            list.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            return list;
        }

        private static Vector2Int Key(Vector4 placement) =>
            new Vector2Int(Mathf.RoundToInt(placement.x * 100f), Mathf.RoundToInt(placement.y * 100f));

        private static void AssertSame(List<Vector4> actual, List<Vector4> expected)
        {
            Assert.That(actual.Count, Is.EqualTo(expected.Count), "Placement count");
            for (int i = 0; i < expected.Count; i++)
            {
                Assert.That(Vector4.Distance(actual[i], expected[i]), Is.LessThan(1e-3f),
                    $"Placement {i}: {actual[i]} against {expected[i]}");
            }
        }

        private static float NearestDistance(List<Vector4> placements, float bucket)
        {
            var grid = new Dictionary<Vector2Int, List<int>>();
            for (int i = 0; i < placements.Count; i++)
            {
                var key = new Vector2Int(Mathf.FloorToInt(placements[i].x / bucket),
                    Mathf.FloorToInt(placements[i].y / bucket));
                if (!grid.TryGetValue(key, out List<int> list)) grid.Add(key, list = new List<int>());
                list.Add(i);
            }
            float nearest = float.PositiveInfinity;
            foreach (KeyValuePair<Vector2Int, List<int>> pair in grid)
            {
                foreach (int i in pair.Value)
                {
                    for (int z = -1; z <= 1; z++)
                    {
                        for (int x = -1; x <= 1; x++)
                        {
                            if (!grid.TryGetValue(pair.Key + new Vector2Int(x, z), out List<int> others)) continue;
                            foreach (int j in others)
                            {
                                if (j == i) continue;
                                nearest = Mathf.Min(nearest, Vector2.Distance(placements[i], placements[j]));
                            }
                        }
                    }
                }
            }
            return nearest;
        }
    }
}
