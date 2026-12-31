using System.Collections;
using System.Collections.Generic;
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
    // Three 100 m tiles in a row, 129 samples each, with level ground at 20 m.
    public sealed class StampPlaceTests
    {
        private const int TileCount = 3;
        private const int Resolution = 129;

        private readonly List<Object> _owned = new();
        private UnityEngine.Terrain[] _tiles;
        private LoogaStampWorld _world;
        private Texture2D _slope;
        private Texture2D _dome;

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
                tile.transform.position = new Vector3(i * 100f, 0f, 0f);
                _tiles[i] = tile.GetComponent<UnityEngine.Terrain>();
            }
            for (int i = 0; i < TileCount; i++)
            {
                _tiles[i].allowAutoConnect = false;
                _tiles[i].SetNeighbors(i > 0 ? _tiles[i - 1] : null, null, i < TileCount - 1 ? _tiles[i + 1] : null, null);
            }
            _world = new GameObject("Stamp World").AddComponent<LoogaStampWorld>();
            _world.SetTerrains(_tiles);
            LoogaHeightStamp ground = AddStamp("Ground", null, FalloffShape.Global, HeightCombineMode.Override);
            ground.transform.position = new Vector3(150f, 20f, 50f);
            ground.transform.localScale = new Vector3(400f, 10f, 200f);
            _slope = Map((x, y) => x);
            _dome = Map((x, y) => Mathf.Clamp01(1f - 2f * new Vector2(x - 0.5f, y - 0.5f).magnitude));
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

        // The places have their own position, height, turn, size and texture. The spline area covers two of them.
        [TestCase(FalloffShape.Range)]
        [TestCase(FalloffShape.SplineArea)]
        public void PlacesGiveTheSameHeightsAsOneStampForEachPlace(FalloffShape shape)
        {
            var places = new (Vector3 position, float turn, Vector3 scale, Texture2D texture)[]
            {
                (new Vector3(95f, 15f, 50f), 30f, new Vector3(70f, 30f, 50f), null),
                (new Vector3(120f, 18f, 40f), 0f, new Vector3(50f, 40f, 60f), _dome),
                (new Vector3(250f, 21f, 55f), 200f, new Vector3(60f, 12f, 60f), null)
            };
            ushort[][] flat = Evaluate();
            var single = new List<GameObject>();
            foreach ((Vector3 position, float turn, Vector3 scale, Texture2D texture) in places)
            {
                LoogaHeightStamp one = AddStamp("Single", texture ? texture : _slope, shape, HeightCombineMode.Max);
                Place(one.transform, position, turn, scale);
                single.Add(one.gameObject);
            }
            ushort[][] expected = Evaluate();
            single.ForEach(Object.DestroyImmediate);

            LoogaHeightStamp stamp = AddStamp("Places", _slope, shape, HeightCombineMode.Max);
            stamp.SetChildPlaces(true);
            Assert.That(Evaluate(), Is.EqualTo(flat), "No places");
            foreach ((Vector3 position, float turn, Vector3 scale, Texture2D texture) in places)
            {
                AddPlace(stamp, position, turn, scale).SetHeightTexture(texture);
            }
            ushort[][] actual = Evaluate();
            for (int i = 0; i < TileCount; i++)
            {
                Assert.That(expected[i], Is.Not.EqualTo(flat[i]), "The places change tile " + i);
                Assert.That(actual[i], Is.EqualTo(expected[i]), "Tile " + i);
            }
        }

        // The places have a texel size of 0.5 m and 1 m, so a detail of 4 m is mip level 3 and 2.
        [Test]
        public void DetailSizeGivesEachPlaceItsMipLevel()
        {
            var texture = new Texture2D(128, 128, TextureFormat.RFloat, true, true);
            _owned.Add(texture);
            var values = new float[128 * 128];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = Mathf.PerlinNoise(i % 128 * 0.31f, i / 128 * 0.31f);
            }
            texture.SetPixelData(values, 0);
            texture.Apply(true);
            var places = new (Vector3 position, Vector3 scale, float mip)[]
            {
                (new Vector3(60f, 15f, 50f), new Vector3(64f, 30f, 64f), 3f),
                (new Vector3(210f, 15f, 50f), new Vector3(128f, 30f, 128f), 2f)
            };
            var single = new List<GameObject>();
            foreach ((Vector3 position, Vector3 scale, float mip) in places)
            {
                LoogaHeightStamp one = AddStamp("Single", texture, FalloffShape.Range, HeightCombineMode.Max);
                one.SetHeight(HeightCombineMode.Max, texture, mip, 1f, Vector2.zero);
                Place(one.transform, position, 0f, scale);
                single.Add(one.gameObject);
            }
            ushort[][] expected = Evaluate();
            single.ForEach(Object.DestroyImmediate);

            LoogaHeightStamp stamp = AddStamp("Places", texture, FalloffShape.Range, HeightCombineMode.Max);
            stamp.SetChildPlaces(true);
            foreach ((Vector3 position, Vector3 scale, float _) in places)
            {
                AddPlace(stamp, position, 0f, scale);
            }
            Assert.That(Evaluate(), Is.Not.EqualTo(expected), "Full detail");
            stamp.SetDetailSize(4f);
            Assert.That(Evaluate(), Is.EqualTo(expected));
        }

        // Before the profile, a slope along an outline needed one Override stamp for each step.
        [Test]
        public void AreaProfileGivesTheSameHeightsAsOneStampForEachStep()
        {
            var steps = new (float distance, float height)[] { (0f, 19f), (6f, 17f), (14f, 16f), (30f, 8f) };
            var single = new List<GameObject>();
            float previous = -0.01f;
            foreach ((float distance, float height) in steps)
            {
                LoogaHeightStamp one = AddStamp("Step", null, FalloffShape.SplineArea, HeightCombineMode.Override);
                one.Falloff.SetShape(FalloffShape.SplineArea, Vector2.one, FalloffEasing.Linear);
                one.Falloff.SetSplineArea(Area(), distance - previous, previous, true);
                Place(one.transform, new Vector3(150f, height, 50f), 0f, new Vector3(400f, 1f, 200f));
                single.Add(one.gameObject);
                previous = distance;
            }
            ushort[][] expected = Evaluate();
            single.ForEach(Object.DestroyImmediate);
            ushort[][] flat = Evaluate();

            LoogaHeightStamp stamp = AddStamp("Profile", null, FalloffShape.SplineArea, HeightCombineMode.Override);
            stamp.Falloff.SetShape(FalloffShape.SplineArea, Vector2.one, FalloffEasing.Linear);
            stamp.Falloff.SetSplineArea(Area(), 0.01f, -0.01f, true);
            Place(stamp.transform, new Vector3(150f, 20f, 50f), 0f, new Vector3(400f, 1f, 200f));
            var profile = new AnimationCurve();
            foreach ((float distance, float height) in steps)
            {
                profile.AddKey(distance, height - 20f);
            }
            for (int i = 0; i < profile.length; i++)
            {
                AnimationUtility.SetKeyLeftTangentMode(profile, i, AnimationUtility.TangentMode.Linear);
                AnimationUtility.SetKeyRightTangentMode(profile, i, AnimationUtility.TangentMode.Linear);
            }
            stamp.SetAreaProfile(profile);
            ushort[][] actual = Evaluate();
            // 4 height units are 2.4 cm: the profile texture rounds the corners between two steps.
            for (int i = 0; i < TileCount; i++)
            {
                Assert.That(expected[i], Is.Not.EqualTo(flat[i]), "The steps change tile " + i);
                Assert.That(actual[i], Is.EqualTo(expected[i]).Within(4), "Tile " + i);
            }

            stamp.SetAreaProfile(AnimationCurve.Constant(0f, 30f, 5f));
            Assert.That(Evaluate(), Is.Not.EqualTo(actual), "A new profile replaces the old one");
            stamp.Falloff.SetShape(FalloffShape.Global, Vector2.one, FalloffEasing.Linear);
            ushort[][] ignored = Evaluate();
            stamp.SetAreaProfile(null);
            Assert.That(Evaluate(), Is.EqualTo(ignored), "A falloff without an area ignores the profile");
        }

        [Test]
        public void OnlyActiveDirectChildrenArePlaces()
        {
            ushort[][] flat = Evaluate();
            LoogaHeightStamp stamp = AddStamp("Places", _dome, FalloffShape.Global, HeightCombineMode.Max);
            stamp.SetChildPlaces(true);
            LoogaStampPlace place = AddPlace(stamp, new Vector3(50f, 20f, 50f), 0f, new Vector3(40f, 20f, 40f));
            Assert.That(Evaluate()[0], Is.Not.EqualTo(flat[0]));
            place.gameObject.SetActive(false);
            Assert.That(Evaluate(), Is.EqualTo(flat), "Inactive object");
            place.gameObject.SetActive(true);
            place.enabled = false;
            Assert.That(Evaluate(), Is.EqualTo(flat), "Disabled place");
            place.enabled = true;
            place.transform.SetParent(new GameObject("Between").transform, true);
            place.transform.parent.SetParent(stamp.transform, true);
            Assert.That(Evaluate(), Is.EqualTo(flat), "Not a direct child");
        }

        [UnityTest]
        public IEnumerator AnEditOfOnePlaceUpdatesOnlyTheGroundNearIt()
        {
            LoogaHeightStamp stamp = AddStamp("Places", _dome, FalloffShape.Range, HeightCombineMode.Override);
            stamp.SetChildPlaces(true);
            AddPlace(stamp, new Vector3(40f, 25f, 50f), 0f, new Vector3(50f, 20f, 50f));
            AddPlace(stamp, new Vector3(150f, 25f, 50f), 0f, new Vector3(30f, 20f, 30f));
            LoogaStampPlace place = AddPlace(stamp, new Vector3(250f, 25f, 50f), 0f, new Vector3(40f, 20f, 40f));
            _world.RequestUpdate();
            yield return Settle();
            Rect? heights = null;
            _world.HeightsUpdated += region => heights = heights.HasValue
                ? Rect.MinMaxRect(Mathf.Min(heights.Value.xMin, region.xMin), 0f, Mathf.Max(heights.Value.xMax, region.xMax), 100f)
                : region;

            place.transform.position += new Vector3(6f, 3f, 4f);
            yield return Check("moved");
            place.transform.localScale = new Vector3(50f, 30f, 30f);
            yield return Check("scaled");
            place.SetHeightTexture(_slope);
            yield return Check("texture");
            LoogaStampPlace copy = Object.Instantiate(place, stamp.transform);
            copy.transform.position = new Vector3(270f, 40f, 60f);
            yield return Check("added");
            copy.transform.SetSiblingIndex(2);
            yield return Check("order");
            Object.DestroyImmediate(copy.gameObject);
            yield return Check("removed");
            place.gameObject.SetActive(false);
            yield return Check("off");
            place.gameObject.SetActive(true);
            yield return Check("on");

            IEnumerator Check(string step)
            {
                heights = null;
                yield return Settle();
                Assert.That(heights.HasValue, Is.True, step + ": the ground updates");
                Assert.That(heights.Value.xMin, Is.GreaterThan(195f), step + ": only near the place");
                List<float[,]> live = Read();
                _world.RebuildHeights();
                Assert.That(live, Is.EqualTo(Read()), step + ": same as a full rebuild");
                yield return Settle();
            }
        }

        private LoogaHeightStamp AddStamp(string name, Texture2D texture, FalloffShape shape, HeightCombineMode mode)
        {
            var stamp = new GameObject(name).AddComponent<LoogaHeightStamp>();
            stamp.transform.SetParent(_world.transform, false);
            stamp.SetHeight(mode, texture, 0f, 1f, Vector2.zero);
            stamp.Falloff.SetShape(shape, new Vector2(0.5f, 1f), FalloffEasing.Smoothstep);
            if (shape == FalloffShape.SplineArea) stamp.Falloff.SetSplineArea(Area(), 15f, 5f);
            return stamp;
        }

        private LoogaSplineArea Area()
        {
            LoogaSplineArea found = _world.GetComponentInChildren<LoogaSplineArea>();
            if (found) return found;
            var spline = new GameObject("Area").AddComponent<SplineContainer>();
            spline.transform.SetParent(_world.transform, false);
            spline.Spline = new Spline(new[]
            {
                new float3(70f, 0f, 20f), new float3(70f, 0f, 80f), new float3(260f, 0f, 80f), new float3(260f, 0f, 20f)
            }, TangentMode.Linear, true);
            var area = spline.gameObject.AddComponent<LoogaSplineArea>();
            area.Set(spline, 256, 40f, false);
            return area;
        }

        private static LoogaStampPlace AddPlace(LoogaHeightStamp stamp, Vector3 position, float turn, Vector3 scale)
        {
            var place = new GameObject("Place").AddComponent<LoogaStampPlace>();
            place.transform.SetParent(stamp.transform, false);
            Place(place.transform, position, turn, scale);
            return place;
        }

        private static void Place(Transform target, Vector3 position, float turn, Vector3 scale)
        {
            target.SetPositionAndRotation(position, Quaternion.Euler(0f, turn, 0f));
            target.localScale = scale;
        }

        private Texture2D Map(System.Func<float, float, float> value)
        {
            const int size = 64;
            var map = new Texture2D(size, size, TextureFormat.RFloat, false, true) { wrapMode = TextureWrapMode.Clamp };
            for (int y = 0; y < size; y++)
            {
                for (int x = 0; x < size; x++)
                {
                    map.SetPixel(x, y, new Color(value(x / (size - 1f), y / (size - 1f)), 0f, 0f));
                }
            }
            map.Apply();
            _owned.Add(map);
            return map;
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
