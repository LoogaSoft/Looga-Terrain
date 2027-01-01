using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // One 100 m tile, 257 samples (0.39 m), 200 m high: one 16-bit step is 6.1 mm. The ground is level at 20 m. A high pool
    // (water at 23 m, x 10 to 40) and a low pool (water at 18 m, x 60 to 90) lie at z 30 to 70.
    public sealed class WaterBedTests
    {
        private const int Resolution = 257;
        private const float RealHeight = 400f;
        private const float Ground = 20f;
        private const float HighLevel = 23f;
        private const float LowLevel = 18f;
        private const float Depth = 0.5f;
        private Scene _scene;
        private TerrainData _data;
        private LoogaStampWorld _world;
        private LoogaWaterBed _bed;
        private readonly List<Mesh> _meshes = new();

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Assert.Ignore("Height stamps require compute shaders.");
            }
            _scene = EditorSceneManager.NewPreviewScene();
            _data = new TerrainData { heightmapResolution = Resolution, size = new Vector3(100f, 200f, 100f) };
            GameObject tile = UnityEngine.Terrain.CreateTerrainGameObject(_data);
            SceneManager.MoveGameObjectToScene(tile, _scene);
            var root = new GameObject("Stamp World");
            SceneManager.MoveGameObjectToScene(root, _scene);
            _world = root.AddComponent<LoogaStampWorld>();
            _world.SetTerrains(new[] { tile.GetComponent<UnityEngine.Terrain>() });
            var ground = new GameObject("Ground").AddComponent<LoogaHeightStamp>();
            ground.transform.SetParent(_world.transform, false);
            ground.transform.position = new Vector3(50f, Ground, 50f);
            ground.transform.localScale = new Vector3(200f, 10f, 200f);
            ground.SetHeight(HeightCombineMode.Override, null, 0f, 1f, Vector2.zero);
            ground.Falloff.SetShape(FalloffShape.Global, Vector2.one, FalloffEasing.Linear);
            var area = new GameObject("Water Area").AddComponent<LoogaWaterArea>();
            area.transform.SetParent(_world.transform, false);
            area.Set(new LoogaWaterSource[] { CreateWater(10f, HighLevel), CreateWater(60f, LowLevel) }, 1024, 32f);
            _bed = new GameObject("Bed").AddComponent<LoogaWaterBed>();
            _bed.transform.SetParent(_world.transform, false);
            _bed.Set(area, Depth, 1f, 0f, 50f);
        }

        [TearDown]
        public void TearDown()
        {
            if (_data == null) return;
            _world.ReleaseResources();
            EditorSceneManager.ClosePreviewScene(_scene);
            Object.DestroyImmediate(_data);
            foreach (Mesh mesh in _meshes)
            {
                Object.DestroyImmediate(mesh);
            }
            _meshes.Clear();
        }

        [Test]
        public void BedWithoutRimKeepsTheGroundOutsideTheWater()
        {
            float[] line = Evaluate();
            Assert.That(At(line, 25f), Is.EqualTo(HighLevel - Depth).Within(0.01f), "High pool");
            Assert.That(At(line, 75f), Is.EqualTo(LowLevel - Depth).Within(0.01f), "Low pool");
            foreach (float x in new[] { 5f, 42f, 50f, 58f, 95f })
            {
                Assert.That(At(line, x), Is.EqualTo(Ground).Within(0.01f), "Ground at x " + x);
            }
        }

        [Test]
        public void RimIsLevelAroundEachWaterBody()
        {
            _bed.SetRim(0.2f, 3f, 2f);
            float[] line = Evaluate();
            Assert.That(At(line, 25f), Is.EqualTo(HighLevel - Depth).Within(0.01f), "High pool");
            Assert.That(At(line, 75f), Is.EqualTo(LowLevel - Depth).Within(0.01f), "Low pool");
            foreach (float x in new[] { 7.5f, 9f, 41f, 42.5f })
            {
                Assert.That(At(line, x), Is.EqualTo(HighLevel + 0.2f).Within(0.02f), "High rim at x " + x);
            }
            foreach (float x in new[] { 57.5f, 59f, 91f, 92.5f })
            {
                Assert.That(At(line, x), Is.EqualTo(LowLevel + 0.2f).Within(0.02f), "Low rim at x " + x);
            }
            Assert.That(At(line, 44f), Is.GreaterThan(Ground + 0.5f).And.LessThan(HighLevel - 0.3f), "Blend");
            foreach (float x in new[] { 4f, 47f, 53f, 97f })
            {
                Assert.That(At(line, x), Is.EqualTo(Ground).Within(0.01f), "Ground at x " + x);
            }
        }

        [Test]
        public void RimGoesDownToTheBedWithoutAStep()
        {
            _bed.SetRim(0.2f, 3f, 2f);
            float[] line = Evaluate();
            // The slope at the edge is 3 * (depth + rim) for each metre: 0.8 m for one sample.
            for (float x = 37f; x < 42.5f; x += 100f / (Resolution - 1))
            {
                Assert.That(Mathf.Abs(At(line, x) - At(line, x + 0.4f)), Is.LessThan(0.6f), "x " + x);
            }
            Assert.That(At(line, 39.6f), Is.LessThan(HighLevel + 0.2f), "Inside the edge");
        }

        [Test]
        public void NearestWaterBodySetsTheRimBetweenTwo()
        {
            _bed.SetRim(0.2f, 15f, 0f);
            float[] line = Evaluate();
            Assert.That(At(line, 48f), Is.EqualTo(HighLevel + 0.2f).Within(0.02f), "Nearer to the high pool");
            Assert.That(At(line, 52f), Is.EqualTo(LowLevel + 0.2f).Within(0.02f), "Nearer to the low pool");
        }

        // Four levels of 0.25 m make the bed 1 m deeper.
        [Test]
        public void BedNoiseLevelsAddUp()
        {
            SetLevels(_bed.BedNoise, 0.25f);
            Assert.That(At(Evaluate(), 25f), Is.EqualTo(HighLevel - Depth - 1f).Within(0.02f));
        }

        // The middle of a pool is 15 m from its edge. Four levels of 4 m move the drop-off past it.
        [TestCase(0f, 2f)]
        [TestCase(4f, 0f)]
        public void DropNoiseLevelsAddUp(float value, float expected)
        {
            _bed.SetDropOff(2f, 4f, 1f);
            SetLevels(_bed.DropNoise, value);
            Assert.That(At(Evaluate(), 25f), Is.EqualTo(HighLevel - Depth - expected).Within(0.02f));
        }

        // Four levels of noise with the same value everywhere.
        private static void SetLevels(StampNoiseSettings noise, float value)
        {
            var level = new StampNoiseLevel(StampNoiseType.Fbm, 0f, 2f * value, 0f, -0.5f);
            noise.Set(StampNoiseType.Fbm, 0f, 2f * value, 0f, -0.5f);
            noise.SetMoreLevels(level, level, level);
        }

        // Heights in metres along x through the middle of both pools.
        private float[] Evaluate()
        {
            using StampHeights heights = _world.EvaluateHeights();
            ushort[] samples = heights.ReadTile(0);
            var line = new float[Resolution];
            for (int x = 0; x < Resolution; x++)
            {
                line[x] = samples[Resolution / 2 * Resolution + x] / 65535f * RealHeight;
            }
            return line;
        }

        private static float At(float[] line, float x)
        {
            return line[Mathf.RoundToInt(x / 100f * (Resolution - 1))];
        }

        private LoogaMeshWaterSource CreateWater(float x, float level)
        {
            var mesh = new Mesh
            {
                vertices = new[] { new Vector3(x, level, 30f), new Vector3(x + 30f, level, 30f),
                    new Vector3(x + 30f, level, 70f), new Vector3(x, level, 70f) },
                triangles = new[] { 0, 3, 2, 0, 2, 1 }
            };
            mesh.RecalculateBounds();
            _meshes.Add(mesh);
            var filter = new GameObject("Water").AddComponent<MeshFilter>();
            filter.transform.SetParent(_world.transform, false);
            filter.sharedMesh = mesh;
            return filter.gameObject.AddComponent<LoogaMeshWaterSource>();
        }
    }
}
