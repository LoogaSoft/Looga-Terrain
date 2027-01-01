using System.Collections;
using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Instancing;
using LoogaSoft.Terrain.Stamps.Editor;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Splines;
using UnityEngine.TestTools;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // Three 100 m tiles in a row. The world finds its terrains in the hierarchy, and the live updates change only the
    // terrains that come, move or go.
    public sealed class WorldTerrainTests
    {
        private const int TileCount = 3;

        private TerrainData[] _data;
        private UnityEngine.Terrain[] _tiles;
        private TerrainLayer[] _layers;
        private GameObject _prefab;
        private LoogaStampWorld _world;
        private Transform _parent;

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Assert.Ignore("Stamps require compute shaders.");
            }
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            _layers = new[] { new TerrainLayer { name = "Layer A" }, new TerrainLayer { name = "Layer B" } };
            _data = new TerrainData[TileCount];
            _tiles = new UnityEngine.Terrain[TileCount];
            for (int i = 0; i < TileCount; i++)
            {
                _data[i] = new TerrainData { heightmapResolution = 33, alphamapResolution = 32 };
                _data[i].size = new Vector3(100f, 200f, 100f);
                GameObject tile = UnityEngine.Terrain.CreateTerrainGameObject(_data[i]);
                tile.name = "Tile " + i;
                tile.transform.position = new Vector3(i * 100f, 0f, 0f);
                _tiles[i] = tile.GetComponent<UnityEngine.Terrain>();
            }
            for (int i = 0; i < TileCount; i++)
            {
                _tiles[i].allowAutoConnect = false;
                _tiles[i].SetNeighbors(i > 0 ? _tiles[i - 1] : null, null, i < TileCount - 1 ? _tiles[i + 1] : null, null);
            }
            _world = new GameObject("Stamp World").AddComponent<LoogaStampWorld>();
            _parent = new GameObject("Terrains").transform;
            _parent.SetParent(_world.transform, false);
            _prefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
        }

        [TearDown]
        public void TearDown()
        {
            if (_data == null) return;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            foreach (TerrainData data in _data)
            {
                Object.DestroyImmediate(data);
            }
            foreach (TerrainLayer layer in _layers)
            {
                Object.DestroyImmediate(layer);
            }
            _data = null;
        }

        [Test]
        public void SetTerrainsMovesThemUnderTheWorld()
        {
            _world.SetTerrains(new[] { _tiles[2], _tiles[0] });
            Assert.That(_tiles[2].transform.parent, Is.EqualTo(_parent));
            Assert.That(_tiles[1].transform.parent, Is.Null);
            Assert.That(_world.Terrains, Is.EqualTo(new[] { _tiles[2], _tiles[0] }), "The order stays");
        }

        [Test]
        public void OnlyBlankTerrainsJoinWithoutAQuestion()
        {
            _world.SetTerrains(new[] { _tiles[0] });
            var heights = new float[33, 33];
            heights[4, 4] = 0.5f;
            _data[1].SetHeights(0, 0, heights);
            _tiles[1].transform.SetParent(_parent, true);
            _tiles[2].transform.SetParent(_parent, true);
            Assert.That(_world.AddBlankTerrains(out bool added), Is.EqualTo(1), "The shaped terrain waits");
            Assert.That(added, Is.True);
            Assert.That(_world.Terrains, Is.EqualTo(new[] { _tiles[0], _tiles[2] }));
            var waiting = new List<UnityEngine.Terrain>();
            _world.GetNewTerrains(waiting);
            Assert.That(waiting, Is.EqualTo(new[] { _tiles[1] }));

            _world.AddTerrains(waiting);
            Assert.That(_world.Terrains, Is.EqualTo(new[] { _tiles[0], _tiles[2], _tiles[1] }));
            _world.GetNewTerrains(waiting);
            Assert.That(waiting, Is.Empty);
        }

        [Test]
        public void ATerrainOutsideTheWorldIsNotUsedUntilItComesBack()
        {
            _world.SetTerrains(_tiles);
            _world.TakeTerrainChange();
            _tiles[1].transform.SetParent(null, true);
            Assert.That(_world.TakeTerrainChange(), Is.EqualTo(new Rect(99f, -1f, 102f, 102f)));
            Assert.That(_world.Terrains, Is.EqualTo(new[] { _tiles[0], _tiles[2] }));
            var outside = new List<UnityEngine.Terrain>();
            _world.GetOutsideTerrains(outside);
            Assert.That(outside, Is.EqualTo(new[] { _tiles[1] }));

            _tiles[1].transform.SetParent(_parent, true);
            Assert.That(_world.TakeTerrainChange().HasValue, Is.True);
            Assert.That(_world.Terrains, Is.EqualTo(_tiles), "It is back at its old place in the order");
            Assert.That(_world.TakeTerrainChange(), Is.Null);

            _tiles[1].transform.SetParent(null, true);
            _world.ForgetOutsideTerrains();
            _world.GetOutsideTerrains(outside);
            Assert.That(outside, Is.Empty);
        }

        [Test]
        public void TheInspectorCountsObjectsWithStamps()
        {
            LoogaObjectStamp stamp = AddStamps();
            stamp.gameObject.AddComponent<LoogaClearStamp>();
            var off = new GameObject("Off").AddComponent<LoogaHeightStamp>();
            off.transform.SetParent(_world.transform, false);
            off.gameObject.SetActive(false);
            var stamps = new Dictionary<GameObject, bool>();
            _world.GetStampObjects(stamps);
            Assert.That(stamps.Count, Is.EqualTo(5));
            Assert.That(stamps.Values.Count(active => active), Is.EqualTo(4));
        }

        [UnityTest]
        public IEnumerator LiveUpdatesFollowTheTerrainsInTheHierarchy()
        {
            LoogaObjectStamp objects = AddStamps();
            _world.SetTerrains(new[] { _tiles[0], _tiles[1] });
            _world.RequestUpdate();
            yield return Settle();
            Assert.That(_world.TextureLayers.Count, Is.EqualTo(2));
            TextureStampEvaluator.TileLayers far = _world.TextureLayers[_tiles[0]];

            // Add a blank terrain. The far terrain keeps its maps, so the update was not a full one.
            _tiles[2].transform.SetParent(_parent, true);
            yield return Settle();
            Assert.That(_world.Terrains, Is.EqualTo(_tiles));
            Assert.That(_world.TextureLayers[_tiles[0]], Is.SameAs(far), "The far terrain did not update");
            Assert.That(_data[2].terrainLayers, Is.EqualTo(_layers));
            Assert.That(PlacementsOn(2), Is.Positive);
            yield return AssertEqualsRebuild("added");

            // Move the last terrain one tile up.
            _tiles[2].transform.position = new Vector3(100f, 0f, 100f);
            yield return Settle();
            Assert.That(PlacementsOn(2), Is.Zero);
            yield return AssertEqualsRebuild("moved");
            _tiles[2].transform.position = new Vector3(200f, 0f, 0f);
            yield return Settle();
            yield return AssertEqualsRebuild("moved back");

            // Take a terrain out. It keeps its heights, and its objects go.
            float[,] kept = _data[2].GetHeights(0, 0, 33, 33);
            _tiles[2].transform.SetParent(null, true);
            yield return Settle();
            Assert.That(_world.Terrains, Is.EqualTo(new[] { _tiles[0], _tiles[1] }));
            Assert.That(PlacementsOn(2), Is.Zero);
            Assert.That(PlacementsOn(1), Is.Positive);
            Assert.That(_world.TextureLayers.ContainsKey(_tiles[2]), Is.False);
            Assert.That(_data[2].GetHeights(0, 0, 33, 33), Is.EqualTo(kept));
            yield return AssertEqualsRebuild("removed");
            Assert.That(objects, Is.Not.Null);

            // Delete a terrain.
            Object.DestroyImmediate(_tiles[1].gameObject);
            yield return Settle();
            Assert.That(_world.Terrains, Is.EqualTo(new[] { _tiles[0] }));
            Assert.That(PlacementsOn(1), Is.Zero);
        }

        [UnityTest]
        public IEnumerator EditsWaitWhileLiveUpdateIsOff()
        {
            AddStamps();
            _world.SetTerrains(_tiles);
            _world.RequestUpdate();
            yield return Settle();
            float[,] before = _data[1].GetHeights(0, 0, 33, 33);

            _world.SetUpdateInEditor(false);
            var hill = Add<LoogaHeightStamp>("Hill", new Vector3(150f, 120f, 50f), new Vector3(60f, 40f, 60f));
            hill.SetHeight(HeightCombineMode.Max, null, 0f, 1f, Vector2.zero);
            double end = EditorApplication.timeSinceStartup + 1.5;
            while (EditorApplication.timeSinceStartup < end) yield return null;
            Assert.That(_data[1].GetHeights(0, 0, 33, 33), Is.EqualTo(before), "The edit waits");
            Assert.That(LoogaStampWorldUpdater.IsSettled(_world), Is.False, "The world knows that an edit waits");

            _world.SetUpdateInEditor(true);
            yield return Settle();
            Assert.That(_data[1].GetHeights(0, 0, 33, 33), Is.Not.EqualTo(before), "The edit shows");
            yield return AssertEqualsRebuild("live again");
        }

        // A height, a texture and an object stamp over all tiles, and a texture stamp over the edge of the last tiles.
        private LoogaObjectStamp AddStamps()
        {
            var height = Add<LoogaHeightStamp>("Height", new Vector3(170f, 60f, 60f), new Vector3(400f, 40f, 300f));
            height.SetHeight(HeightCombineMode.Max, null, 0f, 1f, Vector2.zero);
            height.Falloff.SetShape(FalloffShape.Range, new Vector2(0.3f, 0.9f), FalloffEasing.Linear);
            var ground = Add<LoogaTextureStamp>("Ground", new Vector3(150f, 0f, 100f), new Vector3(600f, 1f, 600f));
            ground.SetTexture(_layers[0], 1f, false);
            ground.Falloff.SetShape(FalloffShape.Global, Vector2.one, FalloffEasing.Linear);
            var patch = Add<LoogaTextureStamp>("Patch", new Vector3(200f, 0f, 50f), new Vector3(120f, 1f, 80f));
            patch.SetTexture(_layers[1], 1f, false);
            patch.Falloff.SetShape(FalloffShape.Range, new Vector2(0.2f, 0.9f), FalloffEasing.Linear);
            var objects = Add<LoogaObjectStamp>("Objects", new Vector3(150f, 0f, 50f), new Vector3(300f, 200f, 100f));
            objects.Falloff.SetShape(FalloffShape.Box, Vector2.one, FalloffEasing.Linear);
            objects.SetSpawning(1f, 0, 1f, false);
            var prototype = new ObjectPrototype(_prefab);
            prototype.SetPick(true, 0f, Vector2.zero, false);
            objects.SetPrototypes(new List<ObjectPrototype> { prototype });
            return objects;
        }

        private T Add<T>(string name, Vector3 position, Vector3 scale) where T : MonoBehaviour
        {
            var stamp = new GameObject(name).AddComponent<T>();
            stamp.transform.SetParent(_world.transform, false);
            stamp.transform.position = position;
            stamp.transform.localScale = scale;
            return stamp;
        }

        // Written placements inside the first position of a tile in the row.
        private int PlacementsOn(int tile)
        {
            int count = 0;
            foreach (InstanceSet.Placement placement in _world.GetComponentInChildren<InstanceSet>().CopyPlacements(_prefab))
            {
                float x = placement.Position.x;
                if (x > tile * 100f + 0.1f && x < (tile + 1) * 100f - 0.1f && placement.Position.z < 100f) count++;
            }
            return count;
        }

        // The stamp world and LoogaTerrain are on one object. An undo of a terrain setting changes no stamp.
        [UnityTest]
        public IEnumerator UndoOfTerrainSettingDoesNotUpdateStamps()
        {
            _world.SetTerrains(_tiles);
            LoogaTerrain settings = _world.gameObject.AddComponent<LoogaTerrain>();
            var stamp = new GameObject("Stamp").AddComponent<LoogaHeightStamp>();
            stamp.transform.SetParent(_world.transform, false);
            stamp.transform.localScale = new Vector3(50f, 20f, 50f);
            SplineContainer line = new GameObject("Outline").AddComponent<SplineContainer>();
            line.transform.SetParent(_world.transform, false);
            line.Spline = new Spline(new[] { new float3(10f, 0f, 10f), new float3(60f, 0f, 10f), new float3(30f, 0f, 60f) },
                TangentMode.Linear, true);
            LoogaSplineArea area = line.gameObject.AddComponent<LoogaSplineArea>();
            area.Set(line, 64, 20f, false);
            stamp.Falloff.SetShape(FalloffShape.SplineArea, Vector2.up, FalloffEasing.Smoothstep);
            stamp.Falloff.SetSplineArea(area, 10f, 0f);
            _world.RebuildHeights();
            yield return Settle();
            var changes = new List<string>();
            System.Action<LoogaStampWorld, string> log = (_, change) => changes.Add(change);
            LoogaStampWorldUpdater.ChangeCaptured += log;
            try
            {
                // The first undo reads the settings that this test set by script.
                for (int run = 0; run < 2; run++)
                {
                    changes.Clear();
                    Undo.IncrementCurrentGroup();
                    var serialized = new SerializedObject(settings);
                    SerializedProperty field = serialized.FindProperty("_hideBehindHills");
                    field.boolValue = !field.boolValue;
                    serialized.ApplyModifiedProperties();
                    yield return Settle();
                    Undo.PerformUndo();
                    yield return Settle();
                }
            }
            finally
            {
                LoogaStampWorldUpdater.ChangeCaptured -= log;
            }
            Assert.That(changes, Is.Empty);
        }

        // The normal undo of Unity turns the object and all objects below it off and on again.
        [Test]
        public void HierarchySafeUndoKeepsObjectsBelowOn()
        {
            LoogaTerrain settings = _world.gameObject.AddComponent<LoogaTerrain>();
            var child = new GameObject("Connection");
            child.transform.SetParent(_world.transform, false);
            child.AddComponent<LoogaSplineConnection>();
            var serialized = new SerializedObject(settings);
            SerializedProperty field = serialized.FindProperty("_hideBehindHills");
            SerializedProperty cameras = serialized.FindProperty("_cameras");
            bool before = field.boolValue;
            Camera camera = new GameObject("Camera").AddComponent<Camera>();
            int switches = 0;
            System.Action<LoogaSplineConnection> count = _ => switches++;
            LoogaSplineConnection.Changed += count;
            try
            {
                Undo.IncrementCurrentGroup();
                cameras.InsertArrayElementAtIndex(0);
                cameras.GetArrayElementAtIndex(0).objectReferenceValue = camera;
                HierarchySafeUndo.Apply(serialized);
                Undo.IncrementCurrentGroup();
                field.boolValue = !before;
                HierarchySafeUndo.Apply(serialized);
                Undo.IncrementCurrentGroup();

                Undo.PerformUndo();
                serialized.Update();
                Assert.That(field.boolValue, Is.EqualTo(before));
                Assert.That(cameras.GetArrayElementAtIndex(0).objectReferenceValue, Is.EqualTo(camera));
                Undo.PerformUndo();
                serialized.Update();
                Assert.That(cameras.arraySize, Is.Zero);
                Undo.PerformRedo();
                Undo.PerformRedo();
                serialized.Update();
                Assert.That(field.boolValue, Is.EqualTo(!before));
                Assert.That(cameras.GetArrayElementAtIndex(0).objectReferenceValue, Is.EqualTo(camera));
                Assert.That(switches, Is.Zero);
            }
            finally
            {
                LoogaSplineConnection.Changed -= count;
                Object.DestroyImmediate(camera.gameObject);
            }
        }

        // A change through the inspector undo must reach the terrains, as a change in the inspector does.
        [UnityTest]
        public IEnumerator HierarchySafeUndoAppliesSettings()
        {
            _world.SetTerrains(_tiles);
            foreach (UnityEngine.Terrain terrain in _tiles)
            {
                terrain.gameObject.AddComponent<LoogaTerrainTile>();
            }
            LoogaTerrain settings = _world.gameObject.AddComponent<LoogaTerrain>();
            yield return Settle();
            LoogaTerrainTile tile = _tiles[0].GetComponent<LoogaTerrainTile>();
            bool before = tile.Plants.Enabled;
            var serialized = new SerializedObject(settings);
            SerializedProperty field = serialized.FindProperty("_renderPlants");
            Undo.IncrementCurrentGroup();
            field.boolValue = !field.boolValue;
            HierarchySafeUndo.Apply(serialized);
            Undo.IncrementCurrentGroup();
            yield return Settle();
            Assert.That(tile.Plants.Enabled, Is.EqualTo(!before));

            Undo.PerformUndo();
            yield return Settle();
            Assert.That(tile.Plants.Enabled, Is.EqualTo(before));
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

        private IEnumerator AssertEqualsRebuild(string step)
        {
            (List<float[,]> heights, List<float[,,]> layers, InstanceSet.Placement[] placements) live = Read();
            _world.RebuildHeights();
            _world.RebuildTextures();
            _world.RebuildPlacements();
            (List<float[,]> heights, List<float[,,]> layers, InstanceSet.Placement[] placements) full = Read();
            Assert.That(live.heights, Is.EqualTo(full.heights), step + ": heights");
            Assert.That(live.layers, Is.EqualTo(full.layers), step + ": layers");
            Assert.That(live.placements.Length, Is.EqualTo(full.placements.Length), step + ": objects");
            yield return Settle();
        }

        private (List<float[,]>, List<float[,,]>, InstanceSet.Placement[]) Read()
        {
            _world.SynchronizeHeights();
            _world.SynchronizeTextures();
            var heights = new List<float[,]>();
            var layers = new List<float[,,]>();
            foreach (UnityEngine.Terrain terrain in _world.Terrains)
            {
                heights.Add(terrain.terrainData.GetHeights(0, 0, 33, 33));
                layers.Add(terrain.terrainData.GetAlphamaps(0, 0, 32, 32));
            }
            return (heights, layers, _world.GetComponentInChildren<InstanceSet>().CopyPlacements(_prefab));
        }
    }
}
