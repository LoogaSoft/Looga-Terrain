using System.Collections;
using System.Collections.Generic;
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
    // Three 100 m tiles in a row, 257 samples each (0.39 m), with level ground at 20 m. One object holds the spline area
    // and the pad, texture and clear stamps of all pads.
    public sealed class PadStampTests
    {
        private const int TileCount = 3;
        private const int Resolution = 257;
        private const float RealHeight = 400f;
        private const float Ground = 20f;

        private TerrainData[] _data;
        private UnityEngine.Terrain[] _tiles;
        private TerrainLayer[] _layers;
        private GameObject _prefab;
        private LoogaStampWorld _world;
        private Transform _parent;
        private LoogaSplineArea _area;
        private LoogaPadStamp _pads;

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
                _data[i] = new TerrainData { heightmapResolution = Resolution, alphamapResolution = 64 };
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
            _world.SetTerrains(_tiles);
            var ground = Add<LoogaHeightStamp>("Ground", new Vector3(150f, Ground, 50f), new Vector3(400f, 10f, 200f));
            ground.SetHeight(HeightCombineMode.Override, null, 0f, 1f, Vector2.zero);
            ground.Falloff.SetShape(FalloffShape.Global, Vector2.one, FalloffEasing.Linear);
            _area = Add<LoogaSplineArea>("Pads", Vector3.zero, Vector3.one);
            _area.Set(null, 512, 6f, false);
            _area.SetChildOutlines(true);
            _pads = _area.gameObject.AddComponent<LoogaPadStamp>();
            _pads.Set(_area, 10f);
            _pads.SetNoise(0f, 30f);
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
        public void EachPadIsLevelAtItsOwnHeight()
        {
            AddPad(new Vector3(30f, 25f, 50f), 20f);
            AddPad(new Vector3(75f, 12f, 50f), 20f).gameObject.AddComponent<LoogaPad>().Fade = 4f;
            AddPad(new Vector3(250f, 30f, 50f), 20f);
            float[] line = Evaluate(0);
            foreach (float x in new[] { 21f, 30f, 39f }) Assert.That(At(line, x), Is.EqualTo(25f).Within(0.01f), "First, x " + x);
            foreach (float x in new[] { 66f, 75f, 84f }) Assert.That(At(line, x), Is.EqualTo(12f).Within(0.01f), "Second, x " + x);
            foreach (float x in new[] { 5f, 9f, 51f, 60f, 90f }) Assert.That(At(line, x), Is.EqualTo(Ground).Within(0.01f), "Ground, x " + x);
            Assert.That(At(line, 45f), Is.EqualTo(22.5f).Within(0.3f), "Middle of the slope of 10 m");
            Assert.That(At(line, 87f), Is.EqualTo(16f).Within(0.6f), "Middle of the slope of 4 m");
            Assert.That(At(Evaluate(2), 50f), Is.EqualTo(30f).Within(0.01f), "Pad on another tile");
            Assert.That(At(Evaluate(1), 50f), Is.EqualTo(Ground).Within(0.01f), "Tile without a pad");
        }

        // The pads replace one height stamp for each pad: Override, spline area falloff with boost = range = fade, fbm
        // noise with an amplitude of half the range.
        [Test]
        public void OnePadIsTheSameAsAHeightStampWithASplineArea()
        {
            SplineContainer outline = AddPad(new Vector3(50f, 30f, 50f), 30f);
            _pads.Set(_area, 15f);
            _pads.SetNoise(0.5f, 30f);
            float[] pad = Evaluate(0);
            _pads.enabled = false;
            var own = Add<LoogaSplineArea>("Own area", Vector3.zero, Vector3.one);
            own.Set(outline, 512, 25f, false);
            var stamp = Add<LoogaHeightStamp>("Own height", new Vector3(50f, 30f, 50f), new Vector3(100f, 1f, 100f));
            stamp.SetHeight(HeightCombineMode.Override, null, 0f, 1f, Vector2.zero);
            stamp.Falloff.SetShape(FalloffShape.SplineArea, new Vector2(0.8f, 1f), FalloffEasing.Smoothstep);
            stamp.Falloff.SetSplineArea(own, 15f, 15f);
            stamp.Falloff.SetNoise(StampNoiseType.Fbm, StampNoiseSpace.World, 1000f / 30f, 7.5f, 0f, 0f);
            float[] single = Evaluate(0);
            for (int i = 0; i < Resolution; i++) Assert.That(pad[i], Is.EqualTo(single[i]).Within(0.013f), "Sample " + i);
        }

        // The pads are 6 m apart and 10 m different in height, and each fade reaches onto the other pad.
        [Test]
        public void TwoPadsStayLevelWhereTheirFadesMeet()
        {
            SplineContainer low = AddPad(new Vector3(37f, 22f, 50f), 20f);
            AddPad(new Vector3(63f, 32f, 50f), 20f);
            float[] line = Evaluate(0);
            for (float x = 27.5f; x < 46.5f; x += 1f) Assert.That(At(line, x), Is.EqualTo(22f).Within(0.02f), "Low pad, x " + x);
            for (float x = 53.5f; x < 72.5f; x += 1f) Assert.That(At(line, x), Is.EqualTo(32f).Within(0.02f), "High pad, x " + x);
            for (int i = 1; i < Resolution; i++)
            {
                Assert.That(Mathf.Abs(line[i] - line[i - 1]), Is.LessThan(1.8f), "No step at sample " + i);
            }
            low.transform.SetAsLastSibling();
            float[] swapped = Evaluate(0);
            for (int i = 0; i < Resolution; i++) Assert.That(swapped[i], Is.EqualTo(line[i]).Within(0.007f), "The order has no effect");
        }

        [UnityTest]
        public IEnumerator AnEditOfOnePadUpdatesOnlyTheGroundNearIt()
        {
            AddSurface();
            AddPad(new Vector3(40f, 25f, 50f), 30f);
            Transform pad = AddPad(new Vector3(250f, 25f, 50f), 30f).transform;
            _world.RequestUpdate();
            yield return Settle();
            Assert.That(PlacementsIn(45f, 55f, 45f), Is.Zero, "The pads are clear");
            Assert.That(PlacementsIn(110f, 190f, 0f), Is.Positive);
            TextureStampEvaluator.TileLayers far = _world.TextureLayers[_tiles[0]];
            Rect? heights = null;
            _world.HeightsUpdated += region => heights = heights.HasValue
                ? Rect.MinMaxRect(Mathf.Min(heights.Value.xMin, region.xMin), 0f, Mathf.Max(heights.Value.xMax, region.xMax), 100f)
                : region;

            pad.position += new Vector3(6f, 3f, 4f);
            yield return Check("moved");
            pad.gameObject.AddComponent<LoogaPad>().Fade = 3f;
            yield return Check("fade");
            pad.GetComponent<LoogaPad>().LevelGround = false;
            yield return Check("not level");
            Assert.That(At(Evaluate(2), 50f), Is.EqualTo(Ground).Within(0.01f), "The ground keeps its shape");
            pad.GetComponent<LoogaPad>().LevelGround = true;
            yield return Check("level");
            // A pad farther out than all others, so the rectangle around all pads grows.
            GameObject copy = Object.Instantiate(pad.gameObject, _area.transform);
            copy.transform.position = new Vector3(275f, 30f, 75f);
            yield return Check("added");
            Object.DestroyImmediate(copy);
            yield return Check("removed");
            pad.gameObject.SetActive(false);
            yield return Check("off");
            Assert.That(At(Evaluate(2), 50f), Is.EqualTo(Ground).Within(0.01f));

            IEnumerator Check(string step)
            {
                heights = null;
                yield return Settle();
                Assert.That(heights.HasValue, Is.True, step + ": the ground updates");
                Assert.That(heights.Value.xMin, Is.GreaterThan(195f), step + ": only near the pad");
                Assert.That(_world.TextureLayers[_tiles[0]], Is.SameAs(far), step + ": the far tile keeps its textures");
                yield return AssertEqualsRebuild(step);
                far = _world.TextureLayers[_tiles[0]];
            }
        }

        // Ground texture and objects on all tiles. The pad object paints its own texture and clears the objects.
        private void AddSurface()
        {
            var ground = Add<LoogaTextureStamp>("Ground texture", new Vector3(150f, 0f, 50f), new Vector3(600f, 1f, 600f));
            ground.SetTexture(_layers[0], 1f, false);
            ground.Falloff.SetShape(FalloffShape.Global, Vector2.one, FalloffEasing.Linear);
            ground.transform.SetAsFirstSibling();
            var surface = _area.gameObject.AddComponent<LoogaTextureStamp>();
            surface.SetTexture(_layers[1], 1f, false);
            surface.Falloff.SetShape(FalloffShape.SplineArea, Vector2.one, FalloffEasing.Linear);
            surface.Falloff.SetSplineArea(_area, 2f, 2f);
            var clear = _area.gameObject.AddComponent<LoogaClearStamp>();
            clear.Falloff.SetShape(FalloffShape.SplineArea, Vector2.one, FalloffEasing.Linear);
            clear.Falloff.SetSplineArea(_area, 1f, 3f);
            var objects = Add<LoogaObjectStamp>("Objects", new Vector3(150f, 0f, 50f), new Vector3(300f, 200f, 100f));
            objects.transform.SetAsFirstSibling();
            objects.Falloff.SetShape(FalloffShape.Box, Vector2.one, FalloffEasing.Linear);
            objects.SetSpawning(1f, 0, 1f, false);
            var prototype = new ObjectPrototype(_prefab);
            prototype.SetPick(true, 0f, Vector2.zero, false);
            objects.SetPrototypes(new List<ObjectPrototype> { prototype });
        }

        private SplineContainer AddPad(Vector3 position, float size)
        {
            var pad = new GameObject("Pad").AddComponent<SplineContainer>();
            pad.transform.SetParent(_area.transform, false);
            pad.transform.position = position;
            float half = 0.5f * size;
            pad.Spline = new Spline(new[]
            {
                new float3(-half, 0f, -half), new float3(-half, 0f, half), new float3(half, 0f, half), new float3(half, 0f, -half)
            }, TangentMode.Linear, true);
            return pad;
        }

        private T Add<T>(string name, Vector3 position, Vector3 scale) where T : MonoBehaviour
        {
            var stamp = new GameObject(name).AddComponent<T>();
            stamp.transform.SetParent(_world.transform, false);
            stamp.transform.position = position;
            stamp.transform.localScale = scale;
            return stamp;
        }

        // Heights in metres along x through the middle of a tile.
        private float[] Evaluate(int tile)
        {
            using StampHeights heights = _world.EvaluateHeights();
            ushort[] samples = heights.ReadTile(tile);
            var line = new float[Resolution];
            for (int x = 0; x < Resolution; x++) line[x] = samples[Resolution / 2 * Resolution + x] / 65535f * RealHeight;
            return line;
        }

        private static float At(float[] line, float x)
        {
            return line[Mathf.RoundToInt(x / 100f * (Resolution - 1))];
        }

        // Placed objects between two x positions, from a z position on.
        private int PlacementsIn(float xMin, float xMax, float zMin)
        {
            int count = 0;
            foreach (InstanceSet.Placement placement in _world.GetComponentInChildren<InstanceSet>().CopyPlacements(_prefab))
            {
                Vector3 position = placement.Position;
                if (position.x > xMin && position.x < xMax && position.z > zMin && position.z < 100f - zMin) count++;
            }
            return count;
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
                heights.Add(terrain.terrainData.GetHeights(0, 0, Resolution, Resolution));
                layers.Add(terrain.terrainData.GetAlphamaps(0, 0, 64, 64));
            }
            return (heights, layers, _world.GetComponentInChildren<InstanceSet>().CopyPlacements(_prefab));
        }
    }
}
