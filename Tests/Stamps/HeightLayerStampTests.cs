using System.Collections;
using System.Collections.Generic;
using LoogaSoft.Terrain.Stamps.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.TestTools;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // Three 100 m tiles in a row, 129 samples each, at different heights of the tile objects, with level ground.
    public sealed class HeightLayerStampTests
    {
        private const int TileCount = 3;
        private const int Resolution = 129;

        private sealed class TestStamp : LoogaHeightLayerStamp
        {
        }

        private readonly List<Object> _owned = new();
        private UnityEngine.Terrain[] _tiles;
        private LoogaStampWorld _world;
        private StampMask _slope;
        private StampMask _weight;

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Assert.Ignore("Stamps require compute shaders.");
            }
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            _tiles = new UnityEngine.Terrain[TileCount];
            for (int i = 0; i < TileCount; i++)
            {
                var data = new TerrainData { heightmapResolution = Resolution, size = new Vector3(100f, 200f, 100f) };
                _owned.Add(data);
                GameObject tile = UnityEngine.Terrain.CreateTerrainGameObject(data);
                tile.transform.position = new Vector3(i * 100f, -20f, 0f);
                _tiles[i] = tile.GetComponent<UnityEngine.Terrain>();
            }
            for (int i = 0; i < TileCount; i++)
            {
                _tiles[i].allowAutoConnect = false;
                _tiles[i].SetNeighbors(i > 0 ? _tiles[i - 1] : null, null, i < TileCount - 1 ? _tiles[i + 1] : null, null);
            }
            _world = new GameObject("Stamp World").AddComponent<LoogaStampWorld>();
            _world.SetTerrains(_tiles);
            AddStamp(new HeightLayer(HeightCombineMode.Override, Rect.MinMaxRect(-50f, -50f, 350f, 150f), 20f, 10f, null));
            _slope = Mask(true);
            _weight = Mask(false);
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            foreach (Object owned in _owned)
            {
                Object.DestroyImmediate(owned);
            }
            _owned.Clear();
        }

        [Test]
        public void LayersGiveTheSameHeightsAsOneStampForEachLayer()
        {
            var layers = new[]
            {
                new HeightLayer(HeightCombineMode.Override, new Rect(20f, 10f, 120f, 70f), 5f, 40f, _slope, _weight),
                new HeightLayer(HeightCombineMode.Add, new Rect(60f, 20f, 90f, 60f), 0f, 3f, _slope),
                new HeightLayer(HeightCombineMode.Max, new Rect(180f, 5f, 60f, 60f), 15f, 30f, _slope, _weight),
                new HeightLayer(HeightCombineMode.Min, new Rect(210f, 30f, 60f, 60f), -10f, 40f, _slope, _weight)
            };
            ushort[][] flat = Evaluate();
            var stamps = new List<GameObject>();
            foreach (HeightLayer layer in layers)
            {
                stamps.Add(AddStamp(layer));
            }
            ushort[][] expected = Evaluate();
            stamps.ForEach(Object.DestroyImmediate);
            TestStamp stamp = AddLayers(layers);
            ushort[][] actual = Evaluate();
            for (int i = 0; i < TileCount; i++)
            {
                Assert.That(expected[i], Is.Not.EqualTo(flat[i]), "The layers change tile " + i);
                Assert.That(actual[i], Is.EqualTo(expected[i]).Within(1), "Tile " + i);
            }

            stamp.SetLayers(System.Array.Empty<HeightLayer>());
            Assert.That(stamp.IsReady, Is.True);
            Assert.That(Evaluate(), Is.EqualTo(flat), "No layers");
        }

        [Test]
        public void AStampWithoutItsMapsWaits()
        {
            ushort[][] flat = Evaluate();
            var stamp = new GameObject("Layers").AddComponent<TestStamp>();
            stamp.transform.SetParent(_world.transform, false);
            Assert.That(stamp.IsReady, Is.False, "No layers yet");
            StampMask lost = Mask(true);
            stamp.SetLayers(new[] { new HeightLayer(HeightCombineMode.Min, new Rect(20f, 10f, 120f, 70f), 0f, 1f, lost) });
            Assert.That(stamp.IsReady, Is.True);
            Object.DestroyImmediate(lost);
            Assert.That(stamp.IsReady, Is.False, "Destroyed map");
            Assert.That(Evaluate(), Is.EqualTo(flat));
        }

        [UnityTest]
        public IEnumerator AChangeOfOneLayerUpdatesOnlyItsGround()
        {
            var layers = new List<HeightLayer>
            {
                new(HeightCombineMode.Max, new Rect(20f, 20f, 50f, 50f), 10f, 30f, _slope, _weight),
                new(HeightCombineMode.Max, new Rect(230f, 20f, 40f, 40f), 10f, 30f, _slope, _weight)
            };
            TestStamp stamp = AddLayers(layers);
            _world.RequestUpdate();
            yield return Settle();
            Rect? heights = null;
            _world.HeightsUpdated += region => heights = SplineGeometry.Union(heights, region);

            layers[1] = new HeightLayer(HeightCombineMode.Max, new Rect(235f, 30f, 40f, 50f), 12f, 30f, _slope, _weight);
            yield return Check("moved");
            layers.Add(new HeightLayer(HeightCombineMode.Add, new Rect(250f, 10f, 45f, 60f), 0f, 2f, _slope));
            yield return Check("added");
            layers.RemoveAt(2);
            yield return Check("removed");

            heights = null;
            stamp.SetLayers(layers);
            stamp.ReplaceSameContent(_slope, Mask(true));
            yield return Settle();
            Assert.That(heights.HasValue, Is.False, "The same content updates nothing");
            layers[0] = stamp.Layers[0];
            layers[1] = stamp.Layers[1];
            stamp.SetLayers(layers, new Rect(240f, 40f, 5f, 5f));
            yield return Settle();
            Assert.That(heights.HasValue && heights.Value.xMin > 200f, Is.True, "Given region");

            IEnumerator Check(string step)
            {
                heights = null;
                stamp.SetLayers(layers);
                yield return Settle();
                Assert.That(heights.HasValue, Is.True, step + ": the ground updates");
                Assert.That(heights.Value.xMin, Is.GreaterThan(195f), step + ": only near the layer");
                List<float[,]> live = Read();
                _world.RebuildHeights();
                Assert.That(live, Is.EqualTo(Read()), step + ": as a rebuild");
                yield return Settle();
            }
        }

        private TestStamp AddLayers(IReadOnlyList<HeightLayer> layers)
        {
            var stamp = new GameObject("Layers").AddComponent<TestStamp>();
            stamp.transform.SetParent(_world.transform, false);
            stamp.SetLayers(layers);
            return stamp;
        }

        // The height stamp that gives the same result as a layer. Add stamps stand at the height of the tiles.
        private GameObject AddStamp(HeightLayer layer)
        {
            var stamp = new GameObject("Stamp").AddComponent<LoogaHeightStamp>();
            stamp.transform.SetParent(_world.transform, false);
            float bottom = layer.Mode == HeightCombineMode.Add ? layer.Bottom - 20f : layer.Bottom;
            stamp.transform.position = new Vector3(layer.Area.center.x, bottom, layer.Area.center.y);
            stamp.transform.localScale = new Vector3(layer.Area.width, layer.Range, layer.Area.height);
            stamp.SetHeight(layer.Mode, null, 0f, 1f, Vector2.zero);
            stamp.Falloff.SetShape(layer.Falloff ? FalloffShape.Texture : FalloffShape.Global, new Vector2(0f, 1f),
                FalloffEasing.Linear);
            if (layer.Height)
            {
                stamp.gameObject.AddComponent<LoogaStampTextureSource>().SetMasks((StampMask)layer.Height,
                    (StampMask)layer.Falloff);
            }
            return stamp.gameObject;
        }

        // A slope along x, or a round weight.
        private StampMask Mask(bool slope)
        {
            const int size = 64;
            StampMask mask = StampMask.Create(slope ? "Slope" : "Weight", size, size, GraphicsFormat.R16_UNorm);
            _owned.Add(mask);
            var pixels = mask.Pixels.Reinterpret<ushort>(1);
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    float radius = new Vector2(x - 31.5f, y - 31.5f).magnitude / 32f;
                    float value = slope ? x / (size - 1f) : Mathf.Clamp01(1.2f - radius);
                    pixels[y * size + x] = (ushort)Mathf.RoundToInt(value * 65535f);
                }
            }
            mask.MarkChanged();
            return mask;
        }

        private ushort[][] Evaluate()
        {
            using StampHeights heights = _world.EvaluateHeights();
            var tiles = new ushort[TileCount][];
            for (int i = 0; i < TileCount; i++)
            {
                tiles[i] = heights.ReadTile(i);
            }
            return tiles;
        }

        private List<float[,]> Read()
        {
            _world.SynchronizeHeights();
            var heights = new List<float[,]>();
            foreach (UnityEngine.Terrain terrain in _tiles)
            {
                heights.Add(terrain.terrainData.GetHeights(0, 0, Resolution, Resolution));
            }
            return heights;
        }

        private IEnumerator Settle()
        {
            // The updater compares the world two times in a second when no editor event comes.
            double start = EditorApplication.timeSinceStartup;
            while (EditorApplication.timeSinceStartup < start + 0.7) yield return null;
            double end = start + 20.0;
            while (!LoogaStampWorldUpdater.IsSettled(_world))
            {
                Assert.That(EditorApplication.timeSinceStartup, Is.LessThan(end), "The world settles");
                yield return null;
            }
        }
    }
}
