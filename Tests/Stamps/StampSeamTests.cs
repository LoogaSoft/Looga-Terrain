using System.Collections.Generic;
using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    /// <summary>
    /// Two tiles that touch evaluate the same values on their common edge, before the edge copy. The second tile can have
    /// twice the samples: each second sample is then at the position of a sample of the first tile.
    /// </summary>
    public sealed class StampSeamTests
    {
        private const int Resolution = 129;
        private const int ControlResolution = 64;
        private const float TileSize = 100f;
        private const float TileHeight = 200f;

        private Scene _scene;
        private TerrainData[] _data;
        private UnityEngine.Terrain[] _terrains;
        private TerrainLayer[] _layers;
        private Mesh _mesh;
        private LoogaStampWorld _world;

        [TearDown]
        public void TearDown()
        {
            if (_data == null) return;
            _world.ReleaseResources();
            EditorSceneManager.ClosePreviewScene(_scene);
            foreach (TerrainData data in _data)
            {
                Object.DestroyImmediate(data);
            }
            foreach (TerrainLayer layer in _layers)
            {
                Object.DestroyImmediate(layer);
            }
            if (_mesh) Object.DestroyImmediate(_mesh);
            _data = null;
        }

        [TestCase(1)]
        [TestCase(2)]
        public void HeightsAreEqualAtTheEdge(int factor)
        {
            CreateTiles(2, factor);
            LoogaHeightStamp turned = AddHeight(HeightCombineMode.Max, 40f, FalloffShape.Range);
            turned.transform.SetPositionAndRotation(new Vector3(104f, 40f, 35f), Quaternion.Euler(0f, 33f, 0f));
            turned.transform.localScale = new Vector3(70f, 10f, 50f);
            AddPath();
            LoogaHeightStamp shore = AddHeight(HeightCombineMode.Add, 6f, FalloffShape.WaterArea);
            shore.Falloff.SetWaterArea(CreateWater(), 4f, 9f);
            var modifiers = new List<LoogaHeightModifier>();
            _world.GetHeightModifiers(modifiers);
            Assert.That(modifiers.Count, Is.EqualTo(3));

            using var evaluator = new HeightStampEvaluator();
            var tiles = new ushort[2][];
            for (int i = 0; i < 2; i++)
            {
                var tile = new StampTile(_terrains[i]);
                RenderTexture output = HeightStampEvaluator.CreateOutput(tile);
                try
                {
                    evaluator.EvaluateTile(tile, modifiers, output);
                    tiles[i] = Read<ushort>(output);
                }
                finally
                {
                    output.Release();
                    Object.DestroyImmediate(output);
                }
            }
            int width = _data[1].heightmapResolution;
            int highest = 0;
            for (int z = 0; z < Resolution; z++)
            {
                int left = tiles[0][z * Resolution + Resolution - 1];
                int right = tiles[1][z * factor * width];
                highest = Mathf.Max(highest, left);
                Assert.That(Mathf.Abs(left - right), Is.LessThanOrEqualTo(1), "Row " + z);
            }
            Assert.That(highest, Is.GreaterThan(1000), "The stamps reach the edge");
        }

        // The stamp ends exactly on the tile edges, far from the origin: float error must not drop the edge samples.
        [TestCase(-3000f)]
        [TestCase(8000f)]
        public void StampThatEndsAtTheTileEdgeCoversTheEdge(float position)
        {
            CreateTiles(1, 1);
            _terrains[0].transform.position = new Vector3(position, 0f, position);
            LoogaHeightStamp stamp = AddHeight(HeightCombineMode.Override, 50f, FalloffShape.Global);
            stamp.transform.position = new Vector3(position + TileSize * 1.5f, 50f, position - TileSize * 0.5f);
            stamp.transform.localScale = new Vector3(TileSize * 3f, 10f, TileSize * 3f);
            using StampHeights heights = _world.EvaluateHeights();
            ushort[] tile = heights.ReadTile(0);
            for (int i = 0; i < Resolution; i++)
            {
                Assert.That(tile[i * Resolution], Is.GreaterThan(1000), "Low x edge, row " + i);
                Assert.That(tile[(Resolution - 1) * Resolution + i], Is.GreaterThan(1000), "High z edge, column " + i);
            }
        }

        [Test]
        public void TexturesAreEqualAtTheEdge()
        {
            CreateTiles(2, 1);
            SetHills();
            AddTexture(0, FalloffShape.Global);
            LoogaTextureStamp steep = AddTexture(1, FalloffShape.Global);
            steep.SlopeFilter.Set(true, new Vector2(30f, 90f), new Vector2(8f, 0f), 1f);
            LoogaTextureStamp turned = AddTexture(2, FalloffShape.Range);
            turned.transform.SetPositionAndRotation(new Vector3(98f, 0f, 60f), Quaternion.Euler(0f, 20f, 0f));
            turned.transform.localScale = new Vector3(60f, 10f, 40f);
            turned.WeightNoise.Set(StampNoiseType.Fbm, 60f, 1f, 0f, 0f);
            LoogaTextureStamp shore = AddTexture(3, FalloffShape.WaterArea);
            shore.Falloff.SetWaterArea(CreateWater(), 3f, 8f);
            var modifiers = new List<LoogaTextureModifier>();
            _world.GetTextureModifiers(modifiers);

            using var heights = new HeightStampEvaluator();
            using var evaluator = new TextureStampEvaluator(heights.DistanceFields, heights.WaterFields);
            using var fields = new TerrainFieldMaps();
            var edges = new Dictionary<int, int>[2][];
            for (int i = 0; i < 2; i++)
            {
                using TextureStampEvaluator.TileLayers tile = evaluator.EvaluateTile(new StampTile(_terrains[i]),
                    modifiers, terrain => terrain ? terrain.terrainData.heightmapTexture : null, fields);
                fields.Release();
                int width = tile.Width;
                Assert.That(width, Is.EqualTo(ControlResolution));
                Color32[] layers = Read<Color32>(tile.Layers);
                Color32[] weights = Read<Color32>(tile.Weights);
                edges[i] = new Dictionary<int, int>[ControlResolution];
                for (int z = 0; z < ControlResolution; z++)
                {
                    int texel = z * width + (i == 0 ? width - 1 : 0);
                    var sums = new Dictionary<int, int>();
                    for (int slot = 0; slot < 4; slot++)
                    {
                        sums.TryGetValue(layers[texel][slot], out int sum);
                        sums[layers[texel][slot]] = sum + weights[texel][slot];
                    }
                    edges[i][z] = sums;
                }
            }
            var used = new HashSet<int>();
            for (int z = 0; z < ControlResolution; z++)
            {
                foreach (KeyValuePair<int, int> pair in edges[0][z])
                {
                    edges[1][z].TryGetValue(pair.Key, out int other);
                    Assert.That(Mathf.Abs(pair.Value - other), Is.LessThanOrEqualTo(2), "Row " + z + " layer " + pair.Key);
                    if (pair.Value > 20) used.Add(pair.Key);
                }
            }
            Assert.That(used.Count, Is.EqualTo(4), "Every stamp paints a part of the edge");
        }

        // A plane of 40 degrees, and the hills for the edge.
        [Test]
        public void SteepnessIsTheTrueAngle()
        {
            CreateTiles(2, 1);
            float rise = Mathf.Tan(40f * Mathf.Deg2Rad) / TileHeight;
            SetHeights((x, z) => 0.05f + rise * x * 0.5f);
            float[][] maps = Steepness();
            // The plane rises half as much for each metre: atan(tan 40 / 2).
            float expected = Mathf.Atan(Mathf.Tan(40f * Mathf.Deg2Rad) * 0.5f) * Mathf.Rad2Deg;
            foreach (int texel in new[] { 64 * Resolution + 64, 64 * Resolution + 128, 3 * Resolution + 1 })
            {
                Assert.That(maps[0][texel] * Mathf.Rad2Deg, Is.EqualTo(expected).Within(0.15f));
            }
            SetHills();
            maps = Steepness();
            for (int z = 0; z < Resolution; z++)
            {
                Assert.That(maps[1][z * Resolution], Is.EqualTo(maps[0][z * Resolution + Resolution - 1]).Within(1e-3f),
                    "Row " + z);
            }
        }

        // Eight tiles in a row under one smooth stamp: a tile gives its state back when its neighbour does not need it.
        [Test]
        public void NeighbourhoodStampsHoldFewStates()
        {
            CreateTiles(8, 1);
            LoogaHeightStamp hill = AddHeight(HeightCombineMode.Override, 30f, FalloffShape.Range);
            hill.transform.position = new Vector3(400f, 30f, 50f);
            hill.transform.localScale = new Vector3(700f, 10f, 90f);
            for (int i = 0; i < 3; i++)
            {
                var smooth = new GameObject("Smooth").AddComponent<LoogaSmoothStamp>();
                smooth.transform.SetParent(_world.transform, false);
                smooth.transform.position = new Vector3(400f, 0f, 50f);
                smooth.transform.localScale = new Vector3(900f, 10f, 200f);
                smooth.Falloff.SetShape(FalloffShape.Global, Vector2.one, FalloffEasing.Linear);
            }
            using StampHeights heights = _world.EvaluateHeights();
            Assert.That(LoogaStampWorld.PeakHeightStates, Is.InRange(2, 5));
            for (int i = 0; i < 7; i++)
            {
                ushort[] left = heights.ReadTile(i), right = heights.ReadTile(i + 1);
                for (int z = 0; z < Resolution; z++)
                {
                    Assert.That(right[z * Resolution], Is.EqualTo(left[z * Resolution + Resolution - 1]));
                }
            }
        }

        private float[][] Steepness()
        {
            var maps = new float[2][];
            using var fields = new TerrainFieldMaps();
            for (int i = 0; i < 2; i++)
            {
                RenderTexture map = fields.GetSteepness(new StampTile(_terrains[i]),
                    terrain => terrain ? terrain.terrainData.heightmapTexture : null);
                half[] values = Read<half>(map);
                maps[i] = System.Array.ConvertAll(values, value => (float)value);
                fields.Release();
            }
            return maps;
        }

        private void CreateTiles(int count, int factor)
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Assert.Ignore("Stamps require compute shaders.");
            }
            _scene = EditorSceneManager.NewPreviewScene();
            _data = new TerrainData[count];
            _terrains = new UnityEngine.Terrain[count];
            _layers = new TerrainLayer[4];
            for (int i = 0; i < _layers.Length; i++)
            {
                _layers[i] = new TerrainLayer { name = "Layer " + i };
            }
            for (int i = 0; i < count; i++)
            {
                int scale = i == 1 ? factor : 1;
                _data[i] = new TerrainData
                {
                    heightmapResolution = (Resolution - 1) * scale + 1,
                    alphamapResolution = ControlResolution,
                    size = new Vector3(TileSize, TileHeight, TileSize),
                    terrainLayers = _layers
                };
                GameObject tile = UnityEngine.Terrain.CreateTerrainGameObject(_data[i]);
                SceneManager.MoveGameObjectToScene(tile, _scene);
                tile.transform.position = new Vector3(i * TileSize, 0f, 0f);
                _terrains[i] = tile.GetComponent<UnityEngine.Terrain>();
            }
            for (int i = 0; i < count; i++)
            {
                _terrains[i].SetNeighbors(i > 0 ? _terrains[i - 1] : null, null, i < count - 1 ? _terrains[i + 1] : null,
                    null);
            }
            var root = new GameObject("Stamp World");
            SceneManager.MoveGameObjectToScene(root, _scene);
            _world = root.AddComponent<LoogaStampWorld>();
            _world.SetTerrains(_terrains);
        }

        private void SetHills()
        {
            SetHeights((x, z) => 0.1f + 0.05f * Mathf.Sin(x * 0.09f) * Mathf.Cos(z * 0.07f));
        }

        // Heights as a share of the terrain height, from the world position.
        private void SetHeights(System.Func<float, float, float> height)
        {
            for (int i = 0; i < _data.Length; i++)
            {
                int resolution = _data[i].heightmapResolution;
                var heights = new float[resolution, resolution];
                for (int z = 0; z < resolution; z++)
                {
                    for (int x = 0; x < resolution; x++)
                    {
                        heights[z, x] = height(i * TileSize + x * TileSize / (resolution - 1),
                            z * TileSize / (resolution - 1));
                    }
                }
                _data[i].SetHeights(0, 0, heights);
            }
        }

        private LoogaHeightStamp AddHeight(HeightCombineMode mode, float height, FalloffShape shape)
        {
            var stamp = new GameObject("Height").AddComponent<LoogaHeightStamp>();
            stamp.transform.SetParent(_world.transform, false);
            stamp.transform.position = new Vector3(100f, height, 50f);
            stamp.transform.localScale = new Vector3(400f, 10f, 400f);
            stamp.SetHeight(mode, null, 0f, 1f, Vector2.zero);
            stamp.Falloff.SetShape(shape, new Vector2(0.3f, 0.9f), FalloffEasing.Linear);
            return stamp;
        }

        private LoogaTextureStamp AddTexture(int layer, FalloffShape shape)
        {
            var stamp = new GameObject("Texture").AddComponent<LoogaTextureStamp>();
            stamp.transform.SetParent(_world.transform, false);
            stamp.transform.position = new Vector3(100f, 0f, 50f);
            stamp.transform.localScale = new Vector3(400f, 10f, 400f);
            stamp.SetTexture(_layers[layer], 1f, false);
            stamp.Falloff.SetShape(shape, new Vector2(0.3f, 0.9f), FalloffEasing.Linear);
            return stamp;
        }

        private void AddPath()
        {
            var container = new GameObject("Spline").AddComponent<SplineContainer>();
            container.transform.SetParent(_world.transform, false);
            container.Spline = new Spline(new[]
            {
                new BezierKnot(new float3(60f, 25f, 95f)), new BezierKnot(new float3(140f, 15f, 70f))
            });
            var path = new GameObject("Path").AddComponent<LoogaSplinePath>();
            path.transform.SetParent(_world.transform, false);
            path.SetSpline(container, new List<LoogaSplinePath.SplineWidths>(), FalloffEasing.Linear);
            path.SetHeight(HeightCombineMode.Override, 4f, 9f, 0f, null, FalloffEasing.Smoothstep);
            path.SetDistanceField(512, 128, 24f, 13f);
        }

        // Water from x 70 to 97 m and z 5 to 25 m: its shore crosses the edge.
        private LoogaWaterArea CreateWater()
        {
            _mesh = new Mesh
            {
                vertices = new[]
                {
                    new Vector3(70f, 2f, 5f), new Vector3(72f, 2f, 25f), new Vector3(97f, 2f, 21f), new Vector3(96f, 2f, 5f)
                },
                triangles = new[] { 0, 1, 2, 0, 2, 3 }
            };
            _mesh.RecalculateBounds();
            var water = new GameObject("Water").AddComponent<MeshFilter>();
            water.transform.SetParent(_world.transform, false);
            water.sharedMesh = _mesh;
            LoogaMeshWaterSource source = water.gameObject.AddComponent<LoogaMeshWaterSource>();
            var area = new GameObject("Water Area").AddComponent<LoogaWaterArea>();
            area.transform.SetParent(_world.transform, false);
            area.Set(new[] { source }, 256, 32f);
            return area;
        }

        private static T[] Read<T>(Texture texture) where T : unmanaged
        {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, 0);
            request.WaitForCompletion();
            Assert.That(request.hasError, Is.False);
            NativeArray<T> data = request.GetData<T>();
            return data.ToArray();
        }
    }
}
