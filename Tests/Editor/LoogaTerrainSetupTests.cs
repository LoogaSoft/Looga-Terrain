using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Terrain.Editor;
using LoogaSoft.Terrain.Stamps;
using LoogaSoft.Terrain.Stamps.Editor;
using LoogaSoft.Terrain.Instances;
using LoogaSoft.Terrain.Surface;
using LoogaSoft.Terrain.Surface.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Tests
{
    public sealed class LoogaTerrainSetupTests
    {
        private const string OutputFolder = "Assets/Tests/LoogaTerrain/WorldSetupGenerated";
        private Scene _scene;
        private TerrainData _terrainData;
        private TemporaryPipeline _pipeline;

        [SetUp]
        public void SetUp()
        {
            _pipeline = new TemporaryPipeline();
            _scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            _terrainData = new TerrainData { heightmapResolution = 33, size = new Vector3(32, 10, 32) };
        }

        [TearDown]
        public void TearDown()
        {
            AssetDatabase.DeleteAsset(OutputFolder);
            if (_terrainData) Object.DestroyImmediate(_terrainData);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            _pipeline.Dispose();
        }

        [Test]
        public void ConfigureConnectsTerrainsOnce()
        {
            GameObject terrain = CreateTerrain(null);
            var camera = new GameObject("Camera", typeof(Camera));
            LoogaTerrain world = CreateWorld();
            Assert.That(TerrainDepthFeature.FindMissing().Count, Is.EqualTo(1));

            LoogaTerrainSetupUtility.Configure(world);
            LoogaTerrainSetupUtility.Configure(world);

            LoogaTerrainTile tile = terrain.GetComponents<LoogaTerrainTile>().Single();
            Assert.That(tile.World, Is.SameAs(world));
            Assert.That(world.Groups.Count, Is.EqualTo(1));
            Assert.That(tile.Renderer.IsReady, Is.True, tile.Renderer.Diagnostic);
            Assert.That(tile.Plants.Enabled, Is.True);
            Assert.That(tile.VirtualTexture.Enabled, Is.False);
            Assert.That(camera.GetComponents<MonoBehaviour>(), Is.Empty, "The camera needs no terrain component.");
            Assert.That(TerrainDepthFeature.FindMissing(), Is.Empty);
        }

        [Test]
        public void UpgradeRemovesTheOldCameraComponents()
        {
            var camera = new GameObject("Camera", typeof(Camera));
            camera.AddComponent<LegacyOcclusionCamera>();
            var data = camera.AddComponent<UniversalAdditionalCameraData>();
            data.requiresDepthOption = CameraOverrideOption.On;
            data.requiresColorOption = CameraOverrideOption.Off;
            var water = camera.AddComponent<LegacyWaterCamera>();
            water._captured = true;
            water._previousDepth = CameraOverrideOption.UsePipelineSettings;
            water._previousColor = CameraOverrideOption.UsePipelineSettings;

            Assert.That(LoogaTerrainUpgrade.Upgrade(_scene, out string report), Is.True, report);

            Assert.That(camera.GetComponents<MonoBehaviour>(), Is.EqualTo(new MonoBehaviour[] { data }));
            Assert.That(data.requiresDepthOption, Is.EqualTo(CameraOverrideOption.UsePipelineSettings));
            // The user changed this option while the component was there.
            Assert.That(data.requiresColorOption, Is.EqualTo(CameraOverrideOption.Off));
            Assert.That(LoogaTerrainUpgrade.Upgrade(_scene, out _), Is.False, "A second run has nothing to do.");
        }

        [Test]
        public void TerrainsShareThePatchCountOfTheFinestHeightmap()
        {
            TerrainRenderer first = CreateTerrain(null).AddComponent<LoogaTerrainTile>().Renderer;
            LoogaTerrain world = CreateWorld();
            LoogaTerrainSetupUtility.Configure(world);
            Assert.That(first.PatchCount, Is.EqualTo(8));

            var fine = new TerrainData { heightmapResolution = 2049, size = new Vector3(32, 10, 32) };
            try
            {
                GameObject second = UnityEngine.Terrain.CreateTerrainGameObject(fine);
                second.transform.position = new Vector3(32, 0, 0);
                LoogaTerrainSetupUtility.Configure(world);
                Camera camera = new GameObject("Camera").AddComponent<Camera>();
                camera.targetTexture = new RenderTexture(64, 64, 24);
                camera.Render();
                Assert.That(second.GetComponent<LoogaTerrainTile>().Renderer.PatchCount, Is.EqualTo(64));
                Assert.That(first.PatchCount, Is.EqualTo(64));
                RenderTexture target = camera.targetTexture;
                camera.targetTexture = null;
                Object.DestroyImmediate(target);
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                Object.DestroyImmediate(fine);
            }
        }

        [Test]
        public void DisabledWorldGivesTheTerrainBackToUnity()
        {
            GameObject owner = CreateTerrain(null);
            var terrain = owner.GetComponent<UnityEngine.Terrain>();
            LoogaTerrain world = CreateWorld();
            LoogaTerrainSetupUtility.Configure(world);
            Assert.That(terrain.drawHeightmap, Is.False);

            world.enabled = false;
            Assert.That(terrain.drawHeightmap, Is.True);
            Assert.That(terrain.drawTreesAndFoliage, Is.True);
            Assert.That(owner.GetComponent<LoogaTerrainTile>().Renderer.Enabled, Is.False);

            world.enabled = true;
            Assert.That(terrain.drawHeightmap, Is.False);
        }

        [Test]
        public void TerrainsConnectInEachEnableOrder([Values(false, true)] bool worldFirst)
        {
            GameObject owner = CreateTerrain(null);
            LoogaTerrain world = CreateWorld();
            LoogaTerrainSetupUtility.Configure(world);
            var tile = owner.GetComponent<LoogaTerrainTile>();
            world.enabled = false;
            tile.enabled = false;

            world.enabled = worldFirst;
            tile.enabled = true;
            world.enabled = true;

            Assert.That(tile.World, Is.SameAs(world));
            Assert.That(tile.Renderer.IsReady, Is.True, tile.Renderer.Diagnostic);
        }

        [Test]
        public void GroupSwitchesChangeOnlyTheirTerrains()
        {
            Transform near = new GameObject("Near").transform;
            Transform far = new GameObject("Far").transform;
            var nearTile = CreateTerrain(near).AddComponent<LoogaTerrainTile>();
            var farTile = CreateTerrain(far).AddComponent<LoogaTerrainTile>();
            LoogaTerrain world = CreateWorld();
            world.Groups.Add(new LoogaTerrain.Group { Root = near });
            world.Groups.Add(new LoogaTerrain.Group { Root = far, Plants = false, Collider = false });
            LoogaTerrainSetupUtility.Configure(world);

            Assert.That(world.Groups.Count, Is.EqualTo(2));
            Assert.That(nearTile.Plants.Enabled, Is.True);
            Assert.That(farTile.Plants.Enabled, Is.False);
            Assert.That(nearTile.GetComponent<TerrainCollider>().enabled, Is.True);
            Assert.That(farTile.GetComponent<TerrainCollider>().enabled, Is.False);

            world.Groups.RemoveAt(1);
            world.Apply();
            Assert.That(farTile.World, Is.Null);
            Assert.That(farTile.Renderer.Enabled, Is.False);
            Assert.That(nearTile.Renderer.Enabled, Is.True);
        }

        [Test]
        public void VirtualTextureSwitchMakesSharedSettings()
        {
            var tile = CreateTerrain(null).AddComponent<LoogaTerrainTile>();
            LoogaTerrain world = CreateWorld();
            world.UseVirtualTexture = true;
            LoogaTerrainSetupUtility.Configure(world);

            Assert.That(world.VirtualTextureSettings, Is.Not.Null);
            Assert.That(world.VirtualTextureSettings.HasShaders, Is.True);
            Assert.That(tile.VirtualTexture.Enabled, Is.True);
            Assert.That(world.GroundCache, Is.Not.Null);

            world.UseVirtualTexture = false;
            world.Apply();
            Assert.That(tile.VirtualTexture.Enabled, Is.False);
            Assert.That(world.GroundCache, Is.Null);
        }

        // A settings asset of an older version can have no encoder.
        [Test]
        public void SetupConnectsMissingVirtualTextureShaders()
        {
            LoogaTerrain world = CreateWorld();
            world.UseVirtualTexture = true;
            LoogaTerrainSetupUtility.Configure(world);
            VirtualTextureSettings settings = world.VirtualTextureSettings;
            settings.SetShaders(settings.FeedbackShader, null, null);
            LoogaTerrainSetupUtility.Configure(world);

            Assert.That(world.VirtualTextureSettings, Is.SameAs(settings));
            Assert.That(settings.HasShaders, Is.True);
        }

        [Test]
        public void LayersTabShowsEachSetting()
        {
            var surface = ScriptableObject.CreateInstance<LoogaTerrainSurface>();
            try
            {
                surface.SetLayers(new[] { new LoogaTerrainSurface.Layer() });
                SerializedProperty layer = new SerializedObject(surface).FindProperty("_layers").GetArrayElementAtIndex(0);
                var shown = new HashSet<string>();
                foreach ((string _, string[] fields) in LoogaTerrainSurfaceEditor.LayerGroups)
                {
                    foreach (string field in fields)
                    {
                        Assert.That(layer.FindPropertyRelative(field), Is.Not.Null, field);
                        shown.Add(layer.propertyPath + "." + field);
                    }
                }

                SerializedProperty child = layer.Copy();
                SerializedProperty end = layer.GetEndProperty();
                child.NextVisible(true);
                while (!SerializedProperty.EqualContents(child, end))
                {
                    bool isGroup = child.propertyPath.EndsWith("._sources");
                    Assert.That(isGroup || shown.Contains(child.propertyPath), Is.True, child.propertyPath);
                    child.NextVisible(isGroup);
                }
            }
            finally
            {
                Object.DestroyImmediate(surface);
            }
        }

        [Test]
        public void VirtualTexturePagesFollowTheScreen()
        {
            var settings = ScriptableObject.CreateInstance<VirtualTextureSettings>();
            try
            {
                // Without an encoder the cache is uncompressed and has fewer pages.
                int full = VirtualTextureSettings.UncompressedPages;
                Assert.That(settings.PagesForPixels(0), Is.EqualTo(full));
                Assert.That(settings.PagesForPixels(VirtualTextureSettings.ReferencePixels), Is.EqualTo(full));
                Assert.That(settings.PagesForPixels(VirtualTextureSettings.ReferencePixels / 4), Is.EqualTo(full / 2));
                Assert.That(settings.PagesForPixels(VirtualTextureSettings.ReferencePixels * 100), Is.EqualTo(VirtualTextureSettings.MaxResidentPages));

                int revision = settings.Revision;
                settings.CacheSize = VirtualTextureCacheSize.Pages256;
                Assert.That(settings.PagesForPixels(VirtualTextureSettings.ReferencePixels), Is.EqualTo(256));
                Assert.That(settings.Revision, Is.Not.EqualTo(revision));
                settings.Configure(1024, 32);
                Assert.That(settings.PagesForPixels(VirtualTextureSettings.ReferencePixels), Is.EqualTo(32));
            }
            finally
            {
                Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void AddTerrainPlacesAConnectedTerrainBesideTheLastOne()
        {
            LoogaTerrain world = CreateWorld();
            LoogaTerrainSetupUtility.AddTerrain(world);
            LoogaTerrainSetupUtility.AddTerrain(world);

            UnityEngine.Terrain[] terrains = world.GetComponentsInChildren<UnityEngine.Terrain>();
            Assert.That(terrains.Length, Is.EqualTo(2));
            Assert.That(terrains[1].transform.position.x - terrains[0].transform.position.x,
                Is.EqualTo(terrains[0].terrainData.size.x));
            Assert.That(terrains.All(item => item.GetComponent<LoogaTerrainTile>().World == world), Is.True);
        }

        [Test]
        public void UpgradeMovesTheOldComponentsToOneWorld()
        {
            var root = new GameObject("Terrains").transform;
            GameObject near = CreateTerrain(root);
            GameObject backdrop = CreateTerrain(null);
            var plantSettings = ScriptableObject.CreateInstance<VegetationSettings>();
            var surface = ScriptableObject.CreateInstance<LoogaTerrainSurface>();
            var material = new Material(Shader.Find("Looga/Terrain/Lit"));
            try
            {
                var renderer = near.AddComponent<LegacyTerrainRenderer>();
                renderer._errorPixels = 3f;
                renderer._surfaceMaterial = material;
                var binding = near.AddComponent<LegacySurfaceBinding>();
                binding._surface = surface;
                binding._restoreBasemapDistance = 512f;
                var plants = near.AddComponent<LegacyVegetationProvider>();
                plants._shadowDistance = 123f;
                plants._worldSourceId = "saved id";
                backdrop.AddComponent<LegacyTerrainRenderer>()._castShadows = false;
                var controller = new GameObject("Looga World").AddComponent<LegacyWorldController>();
                controller._terrainGroups = new[] { new LegacyTerrainGroup { _root = root } };
                controller._vegetationSettings = plantSettings;
                controller._previewVegetationInEditor = false;

                Assert.That(LoogaTerrainUpgrade.Upgrade(_scene, out string report), Is.True, report);

                var world = controller ? null : Object.FindAnyObjectByType<LoogaTerrain>();
                Assert.That(world, Is.Not.Null);
                Assert.That(world.isActiveAndEnabled, Is.True);
                Assert.That(world.Surface, Is.SameAs(surface));
                Assert.That(world.Detail.ErrorPixels, Is.EqualTo(3f));
                Assert.That(world.PlantSettings.ShadowDistance, Is.EqualTo(123f));
                Assert.That(world.VegetationSettings, Is.SameAs(plantSettings));
                Assert.That(world.PreviewPlantsInEditor, Is.False);
                Assert.That(world.Groups.Select(group => group.Root), Is.EqualTo(new[] { root, backdrop.transform }));
                Assert.That(world.Groups.Select(group => group.Plants), Is.EqualTo(new[] { true, false }));
                Assert.That(world.Groups.Select(group => group.CastShadows), Is.EqualTo(new[] { true, false }));
                LoogaTerrainTile tile = near.GetComponent<LoogaTerrainTile>();
                Assert.That(tile.World, Is.SameAs(world));
                Assert.That(tile.Data.SurfaceMaterial, Is.SameAs(material));
                // The empty test surface cannot draw, so the terrain has its own distance back.
                Assert.That(near.GetComponent<UnityEngine.Terrain>().basemapDistance, Is.EqualTo(512f));
                Assert.That(tile.Data.WorldSourceId, Is.EqualTo("saved id"));
                Assert.That(near.GetComponents<MonoBehaviour>().Length, Is.EqualTo(1), "The old components must be gone.");
                Assert.That(LoogaTerrainUpgrade.Upgrade(_scene, out _), Is.False, "A second run has nothing to do.");
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                Object.DestroyImmediate(plantSettings);
                Object.DestroyImmediate(surface);
                Object.DestroyImmediate(material);
            }
        }

        [Test]
        public void InspectorDrawsEachTabAndASearch([Values("0", "1", "2", "3", "4", "5", "6", "shadow", "backlight", "noise")] string page,
            [Values] bool stamps)
        {
            CreateTerrain(null);
            LoogaTerrain world = CreateWorld();
            world.UseVirtualTexture = true;
            world.Surface = ScriptableObject.CreateInstance<LoogaTerrainSurface>();
            world.Surface.SetLayers(new[] { new LoogaTerrainSurface.Layer() });
            LoogaTerrainSetupUtility.Configure(world);
            if (stamps)
            {
                world.gameObject.AddComponent<LoogaStampWorld>();
                var hill = new GameObject("Hill");
                hill.transform.SetParent(world.transform, false);
                hill.AddComponent<LoogaClearStamp>();
            }
            bool search = !int.TryParse(page, out int tab);
            SessionState.SetInt(LoogaTerrainEditor.TabKey, tab);
            var window = ScriptableObject.CreateInstance<InspectorWindow>();
            try
            {
                window.Inspector = UnityEditor.Editor.CreateEditor(world);
                if (search)
                {
                    ((LoogaTerrainEditor)window.Inspector).Search = page;
                }
                window.Show();
                // Unity logs an exception in the inspector as an error, which fails the test.
                window.SendEvent(new Event { type = EventType.Layout });
                window.SendEvent(new Event { type = EventType.Repaint });
                Assert.That(window.Draws, Is.GreaterThan(0));
            }
            finally
            {
                Object.DestroyImmediate(window.Inspector);
                window.Close();
                SessionState.EraseInt(LoogaTerrainEditor.TabKey);
                Object.DestroyImmediate(world.Surface);
            }
        }

        [Test]
        public void ShadingTabDrawsAndSwitchesEachFeature()
        {
            var surface = ScriptableObject.CreateInstance<LoogaTerrainSurface>();
            surface.name = "Feature Test";
            surface.SetLayers(new[] { new LoogaTerrainSurface.Layer() });
            surface.WorldColor.Blend = LoogaTerrainSurface.WorldColorBlend.CrossFade;
            LoogaTerrain world = CreateWorld();
            world.Surface = surface;
            var editor = (LoogaTerrainSurfaceEditor)UnityEditor.Editor.CreateEditor(surface);
            SessionState.SetInt(LoogaTerrainEditor.TabKey, 3);
            var window = ScriptableObject.CreateInstance<InspectorWindow>();
            try
            {
                window.Inspector = UnityEditor.Editor.CreateEditor(world);
                window.Show();
                foreach (TerrainFeature feature in editor.Features)
                {
                    SessionState.SetString(LoogaTerrainSurfaceEditor.FeatureKey, feature.Title);
                    bool before = feature.IsOn();
                    for (int step = 1; step <= 2; step++)
                    {
                        feature.Switch(before == (step == 2));
                        editor.serializedObject.ApplyModifiedProperties();
                        Assert.That(feature.IsOn(), Is.EqualTo(before == (step == 2)), feature.Title);
                        // Unity logs an exception in the inspector as an error, which fails the test.
                        window.SendEvent(new Event { type = EventType.Layout });
                        window.SendEvent(new Event { type = EventType.Repaint });
                    }
                }
                Assert.That(surface.WorldColor.Blend, Is.EqualTo(LoogaTerrainSurface.WorldColorBlend.CrossFade));
                Assert.That(editor.Features.Select(feature => feature.Title), Is.Unique);
            }
            finally
            {
                Object.DestroyImmediate(window.Inspector);
                window.Close();
                SessionState.EraseInt(LoogaTerrainEditor.TabKey);
                SessionState.EraseString(LoogaTerrainSurfaceEditor.FeatureKey);
                Object.DestroyImmediate(editor);
                Object.DestroyImmediate(surface);
            }
        }

        [Test]
        public void PlantsTabDrawsEachFeature([Values] bool hasSettings)
        {
            CreateTerrain(null);
            LoogaTerrain world = CreateWorld();
            LoogaTerrainSetupUtility.Configure(world);
            VegetationSettings settings = hasSettings ? ScriptableObject.CreateInstance<VegetationSettings>() : null;
            if (hasSettings)
            {
                world.SetVegetationSettings(settings);
            }
            world.Covering.Layers[0].Amount = 1f;
            SessionState.SetInt(LoogaTerrainEditor.TabKey, 5);
            var window = ScriptableObject.CreateInstance<InspectorWindow>();
            try
            {
                window.Inspector = UnityEditor.Editor.CreateEditor(world);
                window.Show();
                IReadOnlyList<TerrainFeature> features = ((LoogaTerrainEditor)window.Inspector).PlantFeatures;
                Assert.That(features.Select(feature => feature.Title), Is.Unique);
                Assert.That(features.Count, Is.EqualTo(6));
                foreach (TerrainFeature feature in features)
                {
                    SessionState.SetString(LoogaTerrainEditor.PlantFeatureKey, feature.Title);
                    // Unity logs an exception in the inspector as an error, which fails the test.
                    window.SendEvent(new Event { type = EventType.Layout });
                    window.SendEvent(new Event { type = EventType.Repaint });
                }
                Assert.That(window.Draws, Is.GreaterThanOrEqualTo(features.Count));
            }
            finally
            {
                Object.DestroyImmediate(window.Inspector);
                window.Close();
                SessionState.EraseInt(LoogaTerrainEditor.TabKey);
                SessionState.EraseString(LoogaTerrainEditor.PlantFeatureKey);
                Object.DestroyImmediate(settings);
            }
        }

        [Test]
        public void SurfaceTabsDrawWithoutASurface([Values(2, 3, 4)] int tab)
        {
            CreateTerrain(null);
            LoogaTerrain world = CreateWorld();
            world.Surface = null;
            LoogaTerrainSetupUtility.Configure(world);
            SessionState.SetInt(LoogaTerrainEditor.TabKey, tab);
            var window = ScriptableObject.CreateInstance<InspectorWindow>();
            try
            {
                window.Inspector = UnityEditor.Editor.CreateEditor(world);
                window.Show();
                window.SendEvent(new Event { type = EventType.Layout });
                window.SendEvent(new Event { type = EventType.Repaint });
                Assert.That(window.Draws, Is.GreaterThan(0));
            }
            finally
            {
                Object.DestroyImmediate(window.Inspector);
                window.Close();
                SessionState.EraseInt(LoogaTerrainEditor.TabKey);
            }
        }

        [Test]
        public void LayersThatTheTerrainsUseKeepTheirPlaces()
        {
            var layers = new[] { new TerrainLayer(), new TerrainLayer(), new TerrainLayer() };
            var surface = ScriptableObject.CreateInstance<LoogaTerrainSurface>();
            try
            {
                surface.SetLayers(layers.Select(layer => new LoogaTerrainSurface.Layer(layer)));
                CreateTerrain(null);
                LoogaTerrain world = CreateWorld();
                world.Surface = surface;
                LoogaTerrainSetupUtility.Configure(world);
                _terrainData.terrainLayers = new[] { layers[0], layers[1] };
                Assert.That(LoogaTerrainSurfaceEditor.CountLockedLayers(surface), Is.EqualTo(2));

                // A wrong order must stay possible to correct.
                _terrainData.terrainLayers = new[] { layers[1], layers[0] };
                Assert.That(LoogaTerrainSurfaceEditor.CountLockedLayers(surface), Is.Zero);
            }
            finally
            {
                Object.DestroyImmediate(surface);
                foreach (TerrainLayer layer in layers)
                {
                    Object.DestroyImmediate(layer);
                }
            }
        }

        private sealed class InspectorWindow : EditorWindow
        {
            public UnityEditor.Editor Inspector;
            public int Draws;

            private void OnGUI()
            {
                if (!Inspector) return;

                Inspector.OnInspectorGUI();
                Draws++;
            }
        }

        private GameObject CreateTerrain(Transform parent)
        {
            GameObject terrain = UnityEngine.Terrain.CreateTerrainGameObject(_terrainData);
            terrain.transform.SetParent(parent);
            return terrain;
        }

        private static LoogaTerrain CreateWorld()
        {
            var world = new GameObject("Looga Terrain").AddComponent<LoogaTerrain>();
            world.GeneratedAssetFolder = OutputFolder;
            return world;
        }
    }
}
