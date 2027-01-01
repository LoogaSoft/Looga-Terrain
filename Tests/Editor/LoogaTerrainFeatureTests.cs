using LoogaSoft.Instancing;
using LoogaSoft.Lighting;
using LoogaSoft.Terrain.Editor;
using LoogaSoft.Terrain.Stamps;
using LoogaSoft.Terrain.Surface;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Tests
{
    /// <summary>Tests the world features of Looga Terrain: ground tint, wind, grades, covering and canopy shade.</summary>
    public sealed class LoogaTerrainFeatureTests
    {
        private static readonly int _wind = Shader.PropertyToID("_LoogaFieldDirection");
        private static readonly int _groundCoverState = Shader.PropertyToID("_LoogaGroundCoverState");
        private static readonly int _groundCoverShade = Shader.PropertyToID("_LoogaGroundCoverMapShade");
        private static readonly int _colorState = Shader.PropertyToID("_LoogaWorldColorState");
        private Scene _scene;

        [SetUp]
        public void SetUp()
        {
            _scene = EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [Test]
        public void SwitchesStartAndStopEachFeature()
        {
            LoogaTerrain world = CreateWorld();
            Assert.That(VegetationWind.Current, Is.Null);

            SwitchAll(world, true);
            Assert.That(VegetationWind.Current?.Settings, Is.SameAs(world.Wind));
            Assert.That(VegetationGrades.Current?.Settings, Is.SameAs(world.Grades));
            Assert.That(VegetationCovering.Current?.Settings, Is.SameAs(world.Covering));
            Assert.That(CanopySkyVisibility.Current?.Settings, Is.SameAs(world.CanopyShade));
            Assert.That(GroundTint.Current?.Settings, Is.SameAs(world.GroundTint));

            world.enabled = false;
            Assert.That(VegetationWind.Current, Is.Null);
            world.enabled = true;
            Assert.That(VegetationWind.Current, Is.Not.Null);

            SwitchAll(world, false);
            Assert.That(VegetationWind.Current, Is.Null);
            Assert.That(VegetationGrades.Current, Is.Null);
            Assert.That(VegetationCovering.Current, Is.Null);
            Assert.That(CanopySkyVisibility.Current, Is.Null);
            Assert.That(GroundTint.Current, Is.Null);
        }

        [Test]
        public void ChangedSettingsReachTheShaders()
        {
            LoogaTerrain world = CreateWorld();
            world.UseWind = true;
            world.Wind.Direction = Vector3.forward;
            world.Wind.Strength = 0.5f;
            world.Apply();
            Vector4 first = Shader.GetGlobalVector(_wind);
            world.Wind.Direction = Vector3.right;
            world.Apply();

            Assert.That(Shader.GetGlobalVector(_wind), Is.Not.EqualTo(first));
        }

        [Test]
        public void AnotherFeatureTakesOverWhenTheFirstStops()
        {
            var first = new VegetationWind();
            var second = new VegetationWind();
            first.Start(null);
            UnityEngine.TestTools.LogAssert.Expect(LogType.Error,
                "VegetationWind is on at two places. Only the first one applies.");
            second.Start(null);
            Assert.That(VegetationWind.Current, Is.SameAs(first));

            first.Stop();
            second.Update();
            Assert.That(VegetationWind.Current, Is.SameAs(second));
            second.Stop();
            Assert.That(VegetationWind.Current, Is.Null);
        }

        [Test]
        public void GroundTintUsesTheMapsAndTheLiveMaps()
        {
            var maps = ScriptableObject.CreateInstance<LoogaGroundMaps>();
            var color = new Texture2D(4, 4);
            var coverage = new Texture2D(4, 4);
            var live = new Texture2D(4, 4);
            var area = new Vector4(0f, 0f, 100f, 100f);
            try
            {
                maps.SetColorMap(color, area);
                maps.SetCoverage(coverage, 1, null, 0, area, true);
                LoogaTerrain world = CreateWorld();
                world.UseGroundTint = true;
                world.GroundTint.Maps = maps;
                world.GroundTint.PlantColorScale = 0.5f;
                world.GroundTint.FarPlantTint = new Vector3(1f, 1.5f, 1f);
                world.Apply();

                Assert.That(Shader.GetGlobalVector(_colorState).x, Is.EqualTo(1f));
                Assert.That(Shader.GetGlobalVector(_groundCoverState), Is.EqualTo(new Vector4(1f, 0.5f, 0f, 0f)));
                Assert.That(Shader.GetGlobalVector(_groundCoverShade), Is.EqualTo(new Vector4(1f, 1.5f, 1f, 1f)));
                Assert.That(GroundTint.Current.BoundCoverage, Is.SameAs(coverage));

                GroundTint.Current.SetLiveCoverage(live, null, area);
                Assert.That(GroundTint.Current.BoundCoverage, Is.SameAs(live));
                GroundTint.Current.SetLiveCoverage(null, null, Vector4.zero);
                Assert.That(GroundTint.Current.BoundCoverage, Is.SameAs(coverage));

                world.UseGroundTint = false;
                world.Apply();
                Assert.That(Shader.GetGlobalVector(_colorState), Is.EqualTo(Vector4.zero));
                Assert.That(Shader.GetGlobalVector(_groundCoverState), Is.EqualTo(Vector4.zero));
            }
            finally
            {
                EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
                Object.DestroyImmediate(maps);
                Object.DestroyImmediate(color);
                Object.DestroyImmediate(coverage);
                Object.DestroyImmediate(live);
            }
        }

        [Test]
        public void UpgradeMovesSeparateFeaturesOnce()
        {
            var host = new GameObject("Old Features");
            var wind = host.AddComponent<VegetationWindField>();
            wind.Configure(Vector3.back, 0.7f, 0.1f, 1.5f);
            wind.ConfigureWaves(33f, 0.2f);
            var covering = host.AddComponent<VegetationCoveringField>();
            covering.Layers[0].Amount = 0.6f;
            covering.enabled = false;
            var globals = host.AddComponent<LegacySurfaceGlobals>();
            globals._worldColorScale = 0.8f;
            LoogaTerrain world = CreateWorld();

            Assert.That(LoogaTerrainUpgrade.Upgrade(_scene, out string report), Is.True);
            Assert.That(report, Does.Contain("Ground Tint, Wind, Moss And Snow"));
            Assert.That(host.GetComponents<Component>().Length, Is.EqualTo(1), "Only the Transform must stay.");
            Assert.That(world.UseWind, Is.True);
            Assert.That(world.Wind.Direction, Is.EqualTo(Vector3.back));
            Assert.That(world.Wind.Strength, Is.EqualTo(0.7f));
            Assert.That(world.Wind.GustWavelength, Is.EqualTo(33f));
            Assert.That(world.UseCovering, Is.False, "A component that was off stays off.");
            Assert.That(world.Covering.Layers[0].Amount, Is.EqualTo(0.6f));
            Assert.That(world.UseGroundTint, Is.True);
            Assert.That(world.GroundTint.ColorScale, Is.EqualTo(0.8f));
            Assert.That(world.UseGrades, Is.False);
            Assert.That(VegetationWind.Current?.Settings, Is.SameAs(world.Wind));

            // A component that somebody adds later stays, because it was not part of the old scene.
            world.UseWind = false;
            world.Apply();
            host.AddComponent<VegetationWindField>();
            Assert.That(LoogaTerrainUpgrade.Upgrade(_scene, out _), Is.False);
            Assert.That(host.GetComponent<VegetationWindField>(), Is.Not.Null);
        }

        [Test]
        public void UpgradeMovesThePlacedObjectsOnce([Values(false, true)] bool samePlace)
        {
            GameObject prefab = GameObject.CreatePrimitive(PrimitiveType.Cube);
            LoogaTerrain world = CreateWorld();
            var stamps = world.gameObject.AddComponent<LoogaStampWorld>();
            var owner = new GameObject("Trees").AddComponent<LoogaObjectStamp>();
            owner.transform.SetParent(world.transform, false);
            var holder = new GameObject("Stamp Placements");
            holder.transform.position = samePlace ? Vector3.zero : Vector3.up;
            var old = holder.AddComponent<InstanceSet>();
            old.ConfigureRendering(InstanceWorldContentKind.SceneObject, 6000f, 800f, 0, InstanceQualitySettings.Default,
                InstanceVisibilityMode.Direct);
            InstanceSet.Placement[] placements =
            {
                new() { Position = Vector3.right, Scale = Vector3.one }, new() { Position = Vector3.left, Scale = Vector3.one }
            };
            old.SetEntry(owner, prefab, placements, true, 3);
            stamps.SetPlacementSet(old);
            var vines = new GameObject("Vines").AddComponent<InstanceSurfaceScatter>();
            vines.SetHosts(old, new[] { prefab }, null, null, 0, 0f);

            Assert.That(LoogaTerrainUpgrade.Upgrade(_scene, out string report), Is.EqualTo(samePlace));
            if (!samePlace)
            {
                Assert.That(stamps.PlacementSet, Is.SameAs(old));
                return;
            }
            Assert.That(report, Does.Contain("placed objects"));
            Assert.That(!holder, "The empty object must go.");
            InstanceSet set = stamps.PlacementSet;
            Assert.That(set.gameObject, Is.EqualTo(world.gameObject));
            Assert.That(set.enabled);
            Assert.That(set.MatchesEntry(owner, prefab, placements, true, 3));
            Assert.That(set.ColliderCount, Is.EqualTo(2));
            Assert.That(world.ObjectDrawDistance, Is.EqualTo(6000f));
            Assert.That(set.MaxDistance, Is.EqualTo(6000f));
            Assert.That(set.ShadowDistance, Is.EqualTo(800f));
            Assert.That(new SerializedObject(vines).FindProperty("_hostSet").objectReferenceValue, Is.SameAs(set));
            Assert.That(LoogaTerrainUpgrade.Upgrade(_scene, out _), Is.False);
        }

        private static LoogaTerrain CreateWorld()
        {
            return new GameObject("Looga Terrain").AddComponent<LoogaTerrain>();
        }

        private static void SwitchAll(LoogaTerrain world, bool enabled)
        {
            world.UseWind = enabled;
            world.UseGrades = enabled;
            world.UseCovering = enabled;
            world.UseCanopyShade = enabled;
            world.UseGroundTint = enabled;
            world.Apply();
        }
    }
}
