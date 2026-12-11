using System.Collections.Generic;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // LoogaBiome: the area and the ground filter of the placement stamps under a biome. One flat 1 km tile and a zero
    // Poisson disk, as in PlacementTests: density 1 gives 512 candidates on their grid points.
    public sealed class BiomeTests
    {
        private const int Candidates = 512;

        private Scene _scene;
        private TerrainData _data;
        private Texture2D _disk;
        private GameObject _prefab;
        private LoogaStampWorld _world;
        private TerrainLayer _grass;
        private TerrainLayer _swamp;

        [SetUp]
        public void SetUp()
        {
            _scene = EditorSceneManager.NewPreviewScene();
            _grass = new TerrainLayer { name = "Grass" };
            _swamp = new TerrainLayer { name = "Swamp" };
            _prefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            SceneManager.MoveGameObjectToScene(_prefab, _scene);
            if (!SystemInfo.supportsComputeShaders) return;
            _data = new TerrainData { heightmapResolution = 33, alphamapResolution = 64 };
            _data.size = new Vector3(1000f, 200f, 1000f);
            _data.terrainLayers = new[] { _grass, _swamp };
            GameObject tile = UnityEngine.Terrain.CreateTerrainGameObject(_data);
            SceneManager.MoveGameObjectToScene(tile, _scene);
            var root = new GameObject("Stamp World");
            SceneManager.MoveGameObjectToScene(root, _scene);
            _world = root.AddComponent<LoogaStampWorld>();
            _world.SetTerrains(new[] { tile.GetComponent<UnityEngine.Terrain>() });
            _disk = new Texture2D(16, 1, TextureFormat.RGFloat, false, true);
            _disk.SetPixels(new Color[16]);
            _disk.Apply();
        }

        [TearDown]
        public void TearDown()
        {
            if (_world) _world.ReleaseResources();
            EditorSceneManager.ClosePreviewScene(_scene);
            if (_data) Object.DestroyImmediate(_data);
            if (_disk) Object.DestroyImmediate(_disk);
            Object.DestroyImmediate(_grass);
            Object.DestroyImmediate(_swamp);
        }

        [Test]
        public void ChildTakesTheBiomeArea()
        {
            LoogaBiome biome = Biome(null);
            var child = Child<LoogaObjectStamp>(biome);
            Assert.That(child.Falloff, Is.SameAs(biome.Area), "under the biome");
            child.transform.SetParent(null, true);
            Assert.That(child.Falloff, Is.Not.SameAs(biome.Area), "outside the biome");
            biome.transform.SetParent(null, true);
            biome.enabled = false;
            child.transform.SetParent(biome.transform, true);
            Assert.That(child.Falloff, Is.Not.SameAs(biome.Area), "under a disabled biome");
        }

        [Test]
        public void GroundWeightsCombineWithTheChildFilter()
        {
            LoogaBiome biome = Biome(null);
            biome.SetGround(true, 0f, new[] { new TextureFilterLayer(_swamp, 1f, 1f, 0f) });
            var child = Child<LoogaObjectStamp>(biome);
            var layers = new[] { _grass, _swamp };
            var weights = new Vector4[2];

            child.GetTextureFilterWeights(layers, weights);
            Assert.That(child.TextureFilterEnabled, Is.True, "the biome ground turns the filter on");
            Assert.That(1f - weights[0].x, Is.EqualTo(0f), "grass: not biome ground");
            Assert.That(1f - weights[1].x, Is.EqualTo(1f), "swamp: biome ground");

            // The child's own filter narrows the biome ground: swamp 0.5 x 1, grass 1 x 0.
            child.SetTextureFilter(true, 1f, new[] { new TextureFilterLayer(_swamp, 0.5f, 2f, 0.25f) });
            child.GetTextureFilterWeights(layers, weights);
            Assert.That(1f - weights[0].x, Is.EqualTo(0f), "grass");
            Assert.That(1f - weights[1].x, Is.EqualTo(0.5f).Within(1e-6f), "swamp");
            Assert.That(weights[1].y, Is.EqualTo(2f), "the child keeps its amplitude");
        }

        [Test]
        public void BiomeChangeMarksItsChildren()
        {
            LoogaBiome biome = Biome(null);
            var objects = Child<LoogaObjectStamp>(biome);
            var details = Child<LoogaDetailStamp>(biome);
            var clear = Child<LoogaClearStamp>(biome);
            int objectRevision = objects.Revision, detailRevision = details.Revision, clearRevision = clear.Revision;
            biome.SetGround(true, 1f, new List<TextureFilterLayer>());
            Assert.That(objects.Revision, Is.GreaterThan(objectRevision), "object stamp");
            Assert.That(details.Revision, Is.GreaterThan(detailRevision), "detail stamp");
            Assert.That(clear.Revision, Is.GreaterThan(clearRevision), "clear stamp");
        }

        [Test]
        public void BiomeAreaLimitsTheChildPlacements()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("Placement stamps require compute shaders.");
            // The south half of the tile: a box of 1000 x 500 m around (500, 250). The child's own area is global.
            LoogaBiome biome = Biome(_world.transform);
            biome.transform.position = new Vector3(500f, 0f, 250f);
            biome.transform.localScale = new Vector3(1000f, 100f, 500f);
            biome.Area.SetShape(FalloffShape.Box, Vector2.one, FalloffEasing.Linear);
            biome.SetGround(false, 1f, new List<TextureFilterLayer>());
            LoogaObjectStamp stamp = ObjectStamp(biome);
            IReadOnlyList<StampPlacements.Placement> placements = _world.EvaluatePlacements().Get(stamp, 0);
            // 22 x 11 grid cells of 45 m in the box; edge cells can fall either way (as in PlacementTests).
            Assert.That(placements.Count, Is.InRange(20 * 9, 24 * 13), "half of the tile");
            foreach (StampPlacements.Placement placement in placements)
            {
                Assert.That(placement.Position.z, Is.LessThan(502f), "inside the biome box");
            }
        }

        [Test]
        public void BiomeGroundFilterLimitsTheChildPlacements()
        {
            if (!SystemInfo.supportsComputeShaders) Assert.Ignore("Placement stamps require compute shaders.");
            // A global texture stamp paints the ground; the biome places only on swamp.
            LoogaTextureStamp ground = TextureStamp(_grass);
            LoogaBiome biome = Biome(_world.transform);
            LoogaObjectStamp stamp = ObjectStamp(biome);
            biome.SetGround(true, 0f, new[] { new TextureFilterLayer(_swamp, 1f, 1f, 0f) });
            Assert.That(_world.EvaluatePlacements().Get(stamp, 0).Count, Is.Zero, "grass ground");
            ground.SetTexture(_swamp, 1f, false);
            Assert.That(_world.EvaluatePlacements().Get(stamp, 0).Count, Is.EqualTo(Candidates), "swamp ground");
        }

        private LoogaTextureStamp TextureStamp(TerrainLayer layer)
        {
            var stampObject = new GameObject("Ground");
            SceneManager.MoveGameObjectToScene(stampObject, _scene);
            stampObject.transform.SetParent(_world.transform, false);
            stampObject.transform.position = new Vector3(500f, 0f, 500f);
            stampObject.transform.localScale = new Vector3(1000f, 1f, 1000f);
            var stamp = stampObject.AddComponent<LoogaTextureStamp>();
            stamp.SetTexture(layer, 1f, false);
            stamp.Falloff.SetShape(FalloffShape.Global, Vector2.one, FalloffEasing.Linear);
            return stamp;
        }

        // A biome with a global area over the tile, under the parent (null: the preview scene root).
        private LoogaBiome Biome(Transform parent)
        {
            var biomeObject = new GameObject("Biome");
            SceneManager.MoveGameObjectToScene(biomeObject, _scene);
            if (parent) biomeObject.transform.SetParent(parent, false);
            biomeObject.transform.position = new Vector3(500f, 0f, 500f);
            biomeObject.transform.localScale = new Vector3(1000f, 100f, 1000f);
            var biome = biomeObject.AddComponent<LoogaBiome>();
            biome.Area.SetShape(FalloffShape.Global, Vector2.one, FalloffEasing.Linear);
            return biome;
        }

        // A child stamp at the biome transform.
        private T Child<T>(LoogaBiome biome) where T : LoogaPlacementModifier
        {
            var childObject = new GameObject(typeof(T).Name);
            SceneManager.MoveGameObjectToScene(childObject, _scene);
            childObject.transform.SetParent(biome.transform, false);
            var child = childObject.AddComponent<T>();
            return child;
        }

        private LoogaObjectStamp ObjectStamp(LoogaBiome biome)
        {
            // Its own area does not matter: the biome area replaces it.
            var stamp = Child<LoogaObjectStamp>(biome);
            stamp.SetSpawning(1f, 0, _disk, 1f, 1f, false);
            var prototype = new ObjectPrototype(_prefab);
            prototype.SetPick(true, 0f, Vector2.zero, false);
            stamp.SetPrototypes(new List<ObjectPrototype> { prototype });
            return stamp;
        }
    }
}
