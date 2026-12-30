using System.Collections.Generic;
using System.IO;
using System.Linq;
using LoogaSoft.Terrain.Stamps.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // Three 100 m tiles in a row along x with two layers, a height stamp and a ground rise, so each tile has a layer map, a
    // weight map and base heights.
    public sealed class StampMapTests
    {
        private const int TileCount = 3;
        private const int MapCount = 3 * TileCount;

        private Scene _scene;
        private TerrainData[] _data;
        private UnityEngine.Terrain[] _terrains;
        private TerrainLayer[] _layers;
        private LoogaStampWorld _world;
        private LoogaTextureStamp _box;

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Assert.Ignore("Stamps require compute shaders.");
            }
            _scene = EditorSceneManager.NewPreviewScene();
            _layers = new[] { new TerrainLayer { name = "Layer A" }, new TerrainLayer { name = "Layer B" } };
            _data = new TerrainData[TileCount];
            _terrains = new UnityEngine.Terrain[TileCount];
            for (int i = 0; i < TileCount; i++)
            {
                _data[i] = new TerrainData { heightmapResolution = 129, alphamapResolution = 64 };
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

            var hill = new GameObject("Hill").AddComponent<LoogaHeightStamp>();
            hill.transform.SetParent(_world.transform, false);
            hill.transform.position = new Vector3(120f, 10f, 50f);
            hill.transform.localScale = new Vector3(120f, 40f, 90f);
            hill.Falloff.SetShape(FalloffShape.Range, new Vector2(0.2f, 1f), FalloffEasing.Linear);

            var rise = new GameObject("Rise").AddComponent<LoogaGroundRise>();
            rise.transform.SetParent(_world.transform, false);
            var serialized = new SerializedObject(rise);
            serialized.FindProperty("_area").rectValue = new Rect(0f, 0f, 300f, 100f);
            serialized.ApplyModifiedPropertiesWithoutUndo();

            AddStamp(0, new Vector3(150f, 0f, 50f), new Vector3(300f, 1f, 100f), FalloffShape.Global);
            _box = AddStamp(1, new Vector3(60f, 0f, 50f), new Vector3(30f, 1f, 30f), FalloffShape.Range);
            _world.RebuildTextures();
            foreach (UnityEngine.Terrain terrain in _terrains)
            {
                Assert.That((bool)_world.GetBaseHeights(terrain), Is.True, "Base heights");
            }
            _world.SynchronizeHeights();
            Assert.That(_world.IsIdle, Is.True, "Idle");
        }

        [TearDown]
        public void TearDown()
        {
            if (_data == null) return;
            StampMapWriter.Stop();
            _world.ReleaseResources();
            EditorSceneManager.ClosePreviewScene(_scene);
            foreach (TerrainData data in _data) Object.DestroyImmediate(data);
            foreach (TerrainLayer layer in _layers) Object.DestroyImmediate(layer);
        }

        [Test]
        public void ReleasedMapsComeBackWithTheSameBytes()
        {
            List<StampMap> maps = _world.StoredMaps.ToList();
            Assert.That(maps.Count, Is.EqualTo(MapCount));
            byte[][] before = maps.ConvertAll(Read).ToArray();
            Assert.That(before.Count(bytes => bytes.Distinct().Count() > 1), Is.GreaterThan(3), "Maps with content");

            ReleaseAll();
            Assert.That(maps.TrueForAll(map => !map.Texture), Is.True, "Textures released");
            Assert.That(_world.StoredTextureLayerBytes, Is.EqualTo(0));
            Assert.That(_world.HasAllTextureLayers(), Is.True, "A file is sufficient");

            Assert.That(_world.StoredMaps.ToList(), Is.EqualTo(maps));
            for (int i = 0; i < maps.Count; i++)
            {
                Assert.That((bool)maps[i].Load(), Is.True, "Load of map " + i);
                Assert.That(Read(maps[i]), Is.EqualTo(before[i]), "Map " + i);
            }
            // A second release has the files already.
            Assert.That(_world.ReleaseMaps(), Is.EqualTo(maps.Sum(map => (long)map.Bytes)));
            Assert.That(StampMapWriter.IsBusy, Is.False);
        }

        [Test]
        public void RegionUpdateReadsOnlyItsTilesAndGivesTheSameTextures()
        {
            ReleaseAll();
            Assert.That(MoveBox(new Vector3(75f, 0f, 45f)), Is.EqualTo(1), "Terrains written");
            Assert.That((bool)_world.TextureLayers[_terrains[0]].Layers, Is.True, "The tile of the edit");
            Assert.That((bool)_world.TextureLayers[_terrains[2]].Layers, Is.False, "A tile away from the edit");
            byte[][] updated = ReadAlphamaps();

            _world.RebuildTextures();
            Assert.That(updated, Is.EqualTo(ReadAlphamaps()));
        }

        [Test]
        public void MissingFilesGiveANewEvaluation()
        {
            byte[] heights = Read(_world.CompleteBaseHeights(_terrains[0]));
            ReleaseAll();
            foreach (StampMap map in _world.StoredMaps) File.Delete(map.FilePath);

            Assert.That((bool)_world.GetBaseHeights(_terrains[0]), Is.True);
            Assert.That(Read(_world.CompleteBaseHeights(_terrains[0])), Is.EqualTo(heights));
            Assert.That(MoveBox(new Vector3(75f, 0f, 45f)), Is.EqualTo(TileCount), "All terrains");
            byte[][] updated = ReadAlphamaps();
            _world.RebuildTextures();
            Assert.That(updated, Is.EqualTo(ReadAlphamaps()));
        }

        [Test]
        public void ChangedMapsGetANewFileAndOldFilesGo()
        {
            ReleaseAll();
            var files = new HashSet<string>(_world.StoredMaps.Select(map => map.FilePath));
            Assert.That(files.Count, Is.EqualTo(MapCount));
            MoveBox(new Vector3(75f, 0f, 45f));
            ReleaseAll();
            var newFiles = new HashSet<string>(_world.StoredMaps.Select(map => map.FilePath));
            Assert.That(newFiles.Except(files).Count(), Is.EqualTo(2), "The layer and weight maps of one tile");
            Assert.That(files.Except(newFiles).Any(File.Exists), Is.False, "Files of the old maps");

            _world.ReleaseResources();
            Assert.That(newFiles.Any(File.Exists), Is.False, "Files after the release of the world");
        }

        [Test]
        public void ChangeDuringTheWriteKeepsTheNewMap()
        {
            _world.ReleaseMaps();
            Assert.That(StampMapWriter.IsBusy, Is.True);
            MoveBox(new Vector3(75f, 0f, 45f));
            byte[] changed = Read(_world.TextureLayers[_terrains[0]].WeightsMap);
            StampMapWriter.Complete();
            Assert.That((bool)_world.TextureLayers[_terrains[0]].Weights, Is.True, "The new map has no file yet");
            ReleaseAll();
            StampMap map = _world.TextureLayers[_terrains[0]].WeightsMap;
            map.Load();
            Assert.That(Read(map), Is.EqualTo(changed));
        }

        [Test]
        public void MapThatASaveWritesFirstIsReleased()
        {
            StampMap map = _world.StoredMaps.Last();
            byte[] before = Read(map);
            _world.ReleaseMaps();
            string path = Path.Combine("Temp", "StampMapTests.map");
            File.WriteAllBytes(path, before);
            map.SetFile(path, true);
            StampMapWriter.Complete();
            LoogaStampWorkingMemory.ReleaseWrittenMaps();
            Assert.That(_world.StoredMaps.All(item => !item.Texture), Is.True, "Textures released");
            map.Load();
            Assert.That(Read(map), Is.EqualTo(before));
        }

        [TestCase(false)]
        [TestCase(true)]
        public void NextDomainTakesTheMap(bool released)
        {
            StampMap map = _world.CompleteBaseHeights(_terrains[0]);
            byte[] heights = Read(map);
            if (released) ReleaseAll();
            RenderTextureDescriptor descriptor = HeightStampEvaluator.OutputDescriptor(new StampTile(_terrains[0]));
            var kept = JsonUtility.FromJson<StampMap.Kept>(JsonUtility.ToJson(map.Keep()));
            Assert.That(map.HasContent, Is.False);

            StampMap taken = StampMap.Take(kept, descriptor, "Taken", false);
            Assert.That((bool)taken.Texture, Is.EqualTo(!released));
            taken.Load();
            Assert.That(Read(taken), Is.EqualTo(heights));
            string file = taken.FilePath;
            taken.Dispose();
            Assert.That(file != null && File.Exists(file), Is.False);
        }

        private void ReleaseAll()
        {
            _world.ReleaseMaps();
            StampMapWriter.Complete();
            Assert.That(_world.StoredMaps.All(map => map.FilePath != null && !map.Texture), Is.True, "All maps in files");
        }

        private int MoveBox(Vector3 position)
        {
            Rect old = _box.GetCullRect(HeightMapping.MicroVerseParity);
            _box.transform.position = position;
            Rect moved = _box.GetCullRect(HeightMapping.MicroVerseParity);
            return _world.UpdateTextureRegion(Rect.MinMaxRect(Mathf.Min(old.xMin, moved.xMin),
                Mathf.Min(old.yMin, moved.yMin), Mathf.Max(old.xMax, moved.xMax), Mathf.Max(old.yMax, moved.yMax)));
        }

        private LoogaTextureStamp AddStamp(int layer, Vector3 position, Vector3 scale, FalloffShape shape)
        {
            var stamp = new GameObject("Stamp " + layer).AddComponent<LoogaTextureStamp>();
            stamp.transform.SetParent(_world.transform, false);
            stamp.transform.position = position;
            stamp.transform.localScale = scale;
            stamp.SetTexture(_layers[layer], 1f, false);
            stamp.Falloff.SetShape(shape, new Vector2(0.3f, 1f), FalloffEasing.Linear);
            return stamp;
        }

        private static byte[] Read(StampMap map) => Read(map.Texture);

        private static byte[] Read(Texture texture)
        {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture);
            request.WaitForCompletion();
            Assert.That(request.hasError, Is.False, "Readback");
            return request.GetData<byte>().ToArray();
        }

        private byte[][] ReadAlphamaps()
        {
            return _data.Select(data => Read(data.alphamapTextures[0])).ToArray();
        }
    }
}
