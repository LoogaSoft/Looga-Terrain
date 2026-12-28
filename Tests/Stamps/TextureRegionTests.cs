using System;
using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // Three 100 m tiles in a row along x, each with a 32 x 32 alphamap and two layers.
    public sealed class TextureRegionTests
    {
        private const int AlphamapResolution = 32;
        private const int TileCount = 3;

        private Scene _scene;
        private TerrainData[] _data;
        private UnityEngine.Terrain[] _terrains;
        private TerrainLayer[] _layers;
        private LoogaStampWorld _world;
        private Texture2D _disk;

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Assert.Ignore("Texture stamps require compute shaders.");
            }
            _scene = EditorSceneManager.NewPreviewScene();
            _layers = new[] { new TerrainLayer { name = "Layer A" }, new TerrainLayer { name = "Layer B" } };
            _data = new TerrainData[TileCount];
            _terrains = new UnityEngine.Terrain[TileCount];
            for (int i = 0; i < TileCount; i++)
            {
                _data[i] = new TerrainData { heightmapResolution = 33, alphamapResolution = AlphamapResolution };
                _data[i].size = new Vector3(100f, 200f, 100f);
                _data[i].terrainLayers = _layers;
                GameObject tile = UnityEngine.Terrain.CreateTerrainGameObject(_data[i]);
                tile.transform.position = new Vector3(i * 100f, 0f, 0f);
                SceneManager.MoveGameObjectToScene(tile, _scene);
                _terrains[i] = tile.GetComponent<UnityEngine.Terrain>();
            }
            for (int i = 0; i < TileCount; i++)
            {
                _terrains[i].SetNeighbors(i > 0 ? _terrains[i - 1] : null, null,
                    i < TileCount - 1 ? _terrains[i + 1] : null, null);
            }
            var root = new GameObject("Stamp World");
            SceneManager.MoveGameObjectToScene(root, _scene);
            _world = root.AddComponent<LoogaStampWorld>();
            _world.SetTerrains(_terrains);
        }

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
            Object.DestroyImmediate(_disk);
        }

        [Test]
        public void RegionUpdateEqualsFullRebuild()
        {
            AddStamp(0, new Vector3(150f, 0f, 50f), new Vector3(300f, 1f, 100f), FalloffShape.Global);
            LoogaTextureStamp box = AddStamp(1, new Vector3(60f, 0f, 50f), new Vector3(30f, 1f, 30f), FalloffShape.Box);
            box.Falloff.SetShape(FalloffShape.Box, new Vector2(1f, 0.5f), FalloffEasing.Linear);
            _world.RebuildTextures();
            byte[][] before = ReadAll();

            // Across the edge between tile 0 and tile 1. Tile 2 does not change.
            Rect old = box.GetCullRect(HeightMapping.MicroVerseParity);
            box.transform.position = new Vector3(105f, 0f, 50f);
            Rect region = Rect.MinMaxRect(old.xMin, old.yMin, box.GetCullRect(HeightMapping.MicroVerseParity).xMax,
                old.yMax);
            Assert.That(_world.UpdateTextureRegion(region), Is.EqualTo(2), "Terrains written");
            byte[][] updated = ReadAll();
            Assert.That(updated[2], Is.EqualTo(before[2]), "Tile outside the region");

            _world.RebuildTextures();
            byte[][] full = ReadAll();
            for (int i = 0; i < TileCount; i++)
            {
                Assert.That(updated[i], Is.EqualTo(full[i]), "Tile " + i);
            }
        }

        [Test]
        public void RegionUpdateWithoutStoredMapsRebuildsAll()
        {
            AddStamp(1, new Vector3(150f, 0f, 50f), new Vector3(300f, 1f, 100f), FalloffShape.Global);
            Assert.That(_world.UpdateTextureRegion(new Rect(10f, 10f, 5f, 5f)), Is.EqualTo(TileCount));
            Assert.That(_world.StoredTextureLayerBytes, Is.EqualTo(TileCount * 2L * AlphamapResolution *
                AlphamapResolution * 4));
        }

        [Test]
        public void StoredMapsGiveTheMapsBeforeTheEdgeCopy()
        {
            // The middle tile has other texels, so the edge copy changes the borders of all tiles.
            _data[1].alphamapResolution = AlphamapResolution / 2;
            AddStamp(0, new Vector3(150f, 0f, 50f), new Vector3(300f, 1f, 100f), FalloffShape.Global);
            LoogaTextureStamp stamp = AddStamp(1, new Vector3(150f, 0f, 50f), new Vector3(170f, 1f, 60f),
                FalloffShape.Range);
            stamp.transform.rotation = Quaternion.Euler(0f, 20f, 0f);
            _world.RebuildTextures();
            var raw = new byte[TileCount][];
            bool edgesChange = false;
            for (int i = 0; i < TileCount; i++)
            {
                TextureStampEvaluator.TileLayers stored = _world.TextureLayers[_terrains[i]];
                Assert.That(stored.HasRawMaps, Is.True, "Border texels of tile " + i);
                using TextureStampEvaluator.TileLayers copy = stored.CopyRaw();
                raw[i] = Read(copy);
                edgesChange |= !raw[i].AsSpan().SequenceEqual(Read(stored));
            }
            Assert.That(edgesChange, Is.True, "The edge copy changes texels in this test");

            // A world of one terrain has no edges to copy.
            for (int i = 0; i < TileCount; i++)
            {
                _world.SetTerrains(new[] { _terrains[i] });
                _world.RebuildTextures();
                Assert.That(raw[i], Is.EqualTo(Read(_world.TextureLayers[_terrains[i]])), "Tile " + i);
            }
        }

        [Test]
        public void PlacementsReadTheStoredMapsOnlyWhenTheTexturesAreCurrent()
        {
            AddStamp(0, new Vector3(150f, 0f, 50f), new Vector3(300f, 1f, 100f), FalloffShape.Global);
            LoogaTextureStamp ground = AddStamp(1, new Vector3(60f, 0f, 50f), new Vector3(80f, 1f, 80f),
                FalloffShape.Box);
            var stamp = new GameObject("Objects").AddComponent<LoogaObjectStamp>();
            stamp.transform.SetParent(_world.transform, false);
            stamp.transform.position = new Vector3(150f, 0f, 50f);
            stamp.transform.localScale = new Vector3(300f, 100f, 100f);
            GameObject prefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            SceneManager.MoveGameObjectToScene(prefab, _scene);
            stamp.Falloff.SetShape(FalloffShape.Box, Vector2.one, FalloffEasing.Linear);
            _disk = new Texture2D(16, 1, TextureFormat.RGFloat, false, true);
            _disk.SetPixels(new Color[16]);
            _disk.Apply();
            stamp.SetSpawning(1f, 0, _disk, 1f, 1f, false);
            var prototype = new ObjectPrototype(prefab);
            prototype.SetPick(true, 0f, Vector2.zero, false);
            stamp.SetPrototypes(new[] { prototype });
            stamp.SetTextureFilter(true, 0f, new[] { new TextureFilterLayer(_layers[1], 1f, 0f, 0f) });
            _world.RebuildTextures();
            int full = _world.EvaluatePlacements().Count;
            Assert.That(full, Is.GreaterThan(0), "Placements on layer B");
            Assert.That(CountWithStoredMaps(), Is.EqualTo(full), "Stored maps of current textures");

            // Without a texture update, the stored maps still hold the ground before the change.
            ground.transform.position = new Vector3(400f, 0f, 50f);
            Assert.That(CountWithStoredMaps(), Is.EqualTo(full), "Stored maps of old textures");
            Assert.That(_world.EvaluatePlacements().Count, Is.Not.EqualTo(full), "A full evaluation");
        }

        private int CountWithStoredMaps()
        {
            using PlacementRun run = _world.BeginPlacements(null, null, true, true);
            while (!run.Step())
            {
            }
            return run.Placements.Count;
        }

        private static byte[] Read(TextureStampEvaluator.TileLayers tile)
        {
            var bytes = new List<byte>();
            foreach (RenderTexture map in new[] { tile.Layers, tile.Weights })
            {
                AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(map);
                request.WaitForCompletion();
                Assert.That(request.hasError, Is.False, "Readback");
                bytes.AddRange(request.GetData<byte>().ToArray());
            }
            return bytes.ToArray();
        }

        private LoogaTextureStamp AddStamp(int layer, Vector3 position, Vector3 scale, FalloffShape shape)
        {
            var stamp = new GameObject("Stamp " + layer).AddComponent<LoogaTextureStamp>();
            stamp.transform.SetParent(_world.transform, false);
            stamp.transform.position = position;
            stamp.transform.localScale = scale;
            stamp.SetTexture(_layers[layer], 1f, false);
            stamp.Falloff.SetShape(shape, new Vector2(1f, 1f), FalloffEasing.Linear);
            return stamp;
        }

        // The first alphamap of each terrain, read from the GPU.
        private byte[][] ReadAll()
        {
            var maps = new byte[TileCount][];
            for (int i = 0; i < TileCount; i++)
            {
                AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(_data[i].alphamapTextures[0]);
                request.WaitForCompletion();
                Assert.That(request.hasError, Is.False, "Readback");
                maps[i] = request.GetData<byte>().ToArray();
            }
            return maps;
        }
    }
}
