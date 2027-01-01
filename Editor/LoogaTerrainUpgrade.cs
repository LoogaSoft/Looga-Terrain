using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Instancing;
using LoogaSoft.Lighting;
using LoogaSoft.Terrain.Instances;
using LoogaSoft.Terrain.Stamps;
using LoogaSoft.Terrain.Stamps.Editor;
using LoogaSoft.Terrain.Surface;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>
    /// Moves the components of an old scene (one renderer, surface, cache and plant component on each terrain and a world
    /// controller) to one <see cref="LoogaTerrain"/> and one <see cref="LoogaTerrainTile"/> on each terrain. It runs when
    /// a scene opens and after a script reload. The scene is changed but not saved.
    /// </summary>
    [InitializeOnLoad]
    public static class LoogaTerrainUpgrade
    {
        // The old components of one terrain.
        private sealed class OldTerrain
        {
            public UnityEngine.Terrain Terrain;
            public LegacyTerrainRenderer Renderer;
            public LegacySurfaceBinding Surface;
            public LegacyVirtualTexture Cache;
            public LegacyVegetationProvider Plants;

            public bool IsOld => Renderer || Surface || Cache || Plants;
        }

        static LoogaTerrainUpgrade()
        {
            // Both run before the next editor update, so no tool works with a terrain that is only half converted.
            EditorSceneManager.sceneOpened += (scene, _) => UpgradeOpenScene(scene);
            AssemblyReloadEvents.afterAssemblyReload += UpgradeOpenScenes;
            // At its start, the editor opens the last scenes after the reload and without the sceneOpened event.
            EditorApplication.update += UpgradeFirstScenes;
        }

        private static void UpgradeFirstScenes()
        {
            EditorApplication.update -= UpgradeFirstScenes;
            UpgradeOpenScenes();
        }

        private static void UpgradeOpenScenes()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return;

            for (int index = 0; index < SceneManager.sceneCount; index++)
            {
                UpgradeOpenScene(SceneManager.GetSceneAt(index));
            }
        }

        private static void UpgradeOpenScene(Scene scene)
        {
            if (!scene.isLoaded || !Upgrade(scene, out string report)) return;

            EditorSceneManager.MarkSceneDirty(scene);
            Debug.Log("[Looga Terrain] " + scene.name + ": " + report + " Save the scene to keep the change.");
        }

        /// <summary>
        /// Converts the old components of a scene. Returns false when it has none. A project that upgrades its own
        /// components to Looga Terrain calls this first.
        /// </summary>
        public static bool Upgrade(Scene scene, out string report)
        {
            GameObject[] roots = scene.GetRootGameObjects();
            bool upgraded = UpgradeTerrains(scene, roots, out report);
            int cameras = RemoveCameraComponents(roots);
            if (cameras > 0)
            {
                report = (report + " Removed the terrain and water components of " + cameras + (cameras == 1 ? " camera" : " cameras") +
                    ". Looga Terrain finds the cameras now.").Trim();
                upgraded = true;
            }
            // A new Looga Terrain gives its settings to the set, so the set moves before the features.
            foreach (LoogaStampWorld stamps in Find<LoogaStampWorld>(roots))
            {
                if (!MovePlacements(stamps)) continue;

                report = (report + " Moved the placed objects to " + stamps.name + ".").Trim();
                upgraded = true;
                // The old set had collider objects at the scene root, which are gone.
                roots = scene.GetRootGameObjects();
            }
            LoogaTerrain world = Find<LoogaTerrain>(roots).FirstOrDefault();
            // A scene without terrains keeps its separate features.
            if (!world || world.OwnsFeatures) return upgraded;

            string moved = MoveFeatures(world, false);
            report = (report + (moved.Length > 0 ? " Moved " + moved + " to Looga Terrain on " + world.name + "." : "")).Trim();
            return upgraded || moved.Length > 0;
        }

        // Returns the number of cameras that had one.
        private static int RemoveCameraComponents(GameObject[] roots)
        {
            var cameras = new HashSet<GameObject>();
            foreach (LegacyWaterCamera water in Find<LegacyWaterCamera>(roots))
            {
                cameras.Add(water.gameObject);
                if (water._captured && water.TryGetComponent(out UniversalAdditionalCameraData data))
                {
                    // An option that is not On is a choice of the user.
                    if (data.requiresDepthOption == CameraOverrideOption.On)
                    {
                        data.requiresDepthOption = water._previousDepth;
                    }
                    if (data.requiresColorOption == CameraOverrideOption.On)
                    {
                        data.requiresColorOption = water._previousColor;
                    }
                }
                Object.DestroyImmediate(water);
            }
            foreach (LegacyOcclusionCamera occlusion in Find<LegacyOcclusionCamera>(roots))
            {
                cameras.Add(occlusion.gameObject);
                Object.DestroyImmediate(occlusion);
            }
            return cameras.Count;
        }

        // Earlier versions kept the instance set of the stamps on an object of its own. The placements are relative to the
        // set, so only a set at the place of the stamp world moves. Any other set stays and works as before.
        private static bool MovePlacements(LoogaStampWorld stamps)
        {
            InstanceSet old = stamps.PlacementSet;
            if (!old || old.gameObject == stamps.gameObject || old.gameObject.layer != stamps.gameObject.layer ||
                old.transform.localToWorldMatrix != stamps.transform.localToWorldMatrix ||
                stamps.TryGetComponent(out InstanceSet _) || PrefabUtility.IsPartOfPrefabInstance(old)) return false;

            if (stamps.TryGetComponent(out LoogaTerrain world))
            {
                world.ObjectDrawDistance = old.MaxDistance;
                world.ObjectShadowDistance = old.ShadowDistance;
            }
            bool enabled = old.enabled;
            var set = stamps.gameObject.AddComponent<InstanceSet>();
            set.enabled = false;
            // The old set stops first, so the objects never draw two times.
            old.enabled = false;
            EditorUtility.CopySerialized(old, set);
            stamps.MovePlacementSet(set);
            GameObject[] roots = stamps.gameObject.scene.GetRootGameObjects();
            foreach (InstanceSurfaceScatter scatter in Find<InstanceSurfaceScatter>(roots))
            {
                var serialized = new SerializedObject(scatter);
                SerializedProperty host = serialized.FindProperty("_hostSet");
                if (host.objectReferenceValue != old) continue;

                host.objectReferenceValue = set;
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            GameObject holder = old.gameObject;
            Object.DestroyImmediate(old);
            if (holder.transform.childCount == 0 && holder.GetComponents<Component>().Length == 1)
            {
                Object.DestroyImmediate(holder);
            }
            set.enabled = enabled;
            LoogaStampWorldEditor.UpdateVisibility(stamps.gameObject);
            return true;
        }

        /// <summary>
        /// Moves the features that are on their own components in the scene to Looga Terrain. Returns their names. The
        /// objects of the components stay.
        /// </summary>
        /// <param name="undo">Records the removed components for Undo.</param>
        internal static string MoveFeatures(LoogaTerrain world, bool undo)
        {
            var moved = new List<string>();
            GameObject[] roots = world.gameObject.scene.GetRootGameObjects();
            Move<LegacySurfaceGlobals>(roots, "Ground Tint", moved, undo, old =>
            {
                GroundTintSettings settings = world.GroundTint;
                settings.ColorScale = old._worldColorScale;
                settings.PlantColorScale = old._groundCoverColorScale;
                settings.BareCanopyColor = old._bareCanopyColor;
                if (old._worldColorMap || old._groundCoverMap)
                {
                    settings.Maps = ReadMaps(old);
                }
                world.UseGroundTint = old.isActiveAndEnabled;
            });
            Move<VegetationWindField>(roots, "Wind", moved, undo, old =>
            {
                old.WriteSettings(world.Wind);
                world.UseWind = old.isActiveAndEnabled;
            });
            Move<VegetationGradeField>(roots, "Color Grades", moved, undo, old =>
            {
                old.WriteSettings(world.Grades);
                world.UseGrades = old.isActiveAndEnabled;
            });
            Move<VegetationCoveringField>(roots, "Moss And Snow", moved, undo, old =>
            {
                old.WriteSettings(world.Covering);
                world.UseCovering = old.isActiveAndEnabled;
            });
            Move<CanopySkyOcclusion>(roots, "Canopy Shade", moved, undo, old =>
            {
                old.WriteSettings(world.CanopyShade);
                world.UseCanopyShade = old.isActiveAndEnabled;
            });
            world.OwnsFeatures = true;
            world.Apply();
            return string.Join(", ", moved);
        }

        // The first enabled component gives the settings. The others had no effect.
        private static void Move<T>(GameObject[] roots, string name, List<string> moved, bool undo,
            System.Action<T> read) where T : MonoBehaviour
        {
            List<T> found = Find<T>(roots);
            if (found.Count == 0) return;

            read(found.FirstOrDefault(item => item.isActiveAndEnabled) ?? found[0]);
            foreach (T item in found)
            {
                if (undo)
                {
                    Undo.DestroyObjectImmediate(item);
                }
                else
                {
                    Object.DestroyImmediate(item);
                }
            }
            moved.Add(name);
        }

        // The scene holds the new maps object. It needs no asset.
        private static LoogaGroundMaps ReadMaps(LegacySurfaceGlobals old)
        {
            var maps = ScriptableObject.CreateInstance<LoogaGroundMaps>();
            maps.name = "Ground Maps";
            maps.SetColorMap(old._worldColorMap, old._worldColorArea);
            maps.SetCoverage(old._groundCoverMap, 0, old._groundCoverCanopy, 0, old._groundCoverArea, true);
            return maps;
        }

        private static bool UpgradeTerrains(Scene scene, GameObject[] roots, out string report)
        {
            report = string.Empty;
            var controller = Find<LegacyWorldController>(roots).FirstOrDefault();
            List<LegacyGroundCacheBindings> bindings = Find<LegacyGroundCacheBindings>(roots);
            List<OldTerrain> terrains = Find<UnityEngine.Terrain>(roots).Select(Read).Where(terrain => terrain.IsOld).ToList();
            if (!controller && bindings.Count == 0 && terrains.Count == 0) return false;

            LoogaTerrain world = Find<LoogaTerrain>(roots).FirstOrDefault();
            bool created = !world;
            if (created)
            {
                world = CreateWorld(scene, roots, controller);
                // The tiles must not take half of the settings.
                world.enabled = false;
                ReadSettings(world, controller, bindings, terrains);
                ReadGroups(world, controller, terrains);
            }
            foreach (OldTerrain terrain in terrains)
            {
                Convert(terrain);
            }
            foreach (LegacyGroundCacheBindings binding in bindings)
            {
                Object.DestroyImmediate(binding);
            }
            if (controller)
            {
                Object.DestroyImmediate(controller);
            }
            if (created)
            {
                world.enabled = true;
            }
            report = "moved the settings of " + terrains.Count + " terrains to Looga Terrain on " + world.name + ".";
            return true;
        }

        // The main control goes on the object with the stamps, which is the top object of the terrains.
        private static LoogaTerrain CreateWorld(Scene scene, GameObject[] roots, LegacyWorldController controller)
        {
            LoogaStampWorld stamps = Find<LoogaStampWorld>(roots).FirstOrDefault();
            GameObject owner = stamps ? stamps.gameObject : controller ? controller.gameObject : null;
            if (!owner)
            {
                owner = new GameObject("Looga Terrain");
                SceneManager.MoveGameObjectToScene(owner, scene);
            }
            return owner.AddComponent<LoogaTerrain>();
        }

        private static void ReadSettings(LoogaTerrain world, LegacyWorldController controller,
            List<LegacyGroundCacheBindings> bindings, List<OldTerrain> terrains)
        {
            LoogaTerrainSetupUtility.AssignPackageAssets(world, null);
            world.Surface = MostUsed(terrains.Where(item => item.Surface).Select(item => item.Surface._surface));
            LegacySurfaceBinding surface = terrains.Select(item => item.Surface).FirstOrDefault(item => item);
            if (surface)
            {
                world.PackControls = surface._packControls;
            }

            LegacyTerrainRenderer renderer = terrains.Select(item => item.Renderer).FirstOrDefault(item => item);
            world.RenderTerrain = controller ? controller._renderTerrain : renderer;
            if (renderer)
            {
                world.Detail = ReadDetail(renderer);
            }

            LegacyVirtualTexture cache = terrains.Select(item => item.Cache).FirstOrDefault(item => item && item.enabled);
            world.UseVirtualTexture = cache;
            world.VirtualTextureSettings = cache ? cache._settings : controller ? controller._virtualTextureSettings : null;
            world.ShareGroundWithPlants = bindings.Any(item => item.enabled);

            LegacyVegetationProvider plants = terrains.Select(item => item.Plants).FirstOrDefault(item => item && item.enabled);
            world.RenderPlants = controller ? controller._renderVegetation : plants;
            VegetationSettings shared = controller ? controller._vegetationSettings : null;
            if (plants)
            {
                world.PlantSettings = ReadPlants(plants);
                if (!shared)
                {
                    shared = plants._vegetationSettings;
                }
            }
            if (shared)
            {
                world.SetVegetationSettings(shared);
            }

            if (controller)
            {
                world.PreviewPlantsInEditor = controller._previewVegetationInEditor;
                world.GeneratedAssetFolder = controller._generatedAssetFolder;
            }
        }

        // One group for each root of the old controller, then one for the parent of the other terrains.
        private static void ReadGroups(LoogaTerrain world, LegacyWorldController controller, List<OldTerrain> terrains)
        {
            var groups = new List<(Transform Root, List<OldTerrain> Members)>();
            foreach (LegacyTerrainGroup group in controller ? controller._terrainGroups : System.Array.Empty<LegacyTerrainGroup>())
            {
                if (group._root)
                {
                    groups.Add((group._root, new List<OldTerrain>()));
                }
            }
            foreach (OldTerrain terrain in terrains)
            {
                Transform transform = terrain.Terrain.transform;
                int index = groups.FindIndex(group => transform.IsChildOf(group.Root));
                if (index < 0)
                {
                    index = groups.Count;
                    groups.Add((transform.parent ? transform.parent : transform, new List<OldTerrain>()));
                }
                groups[index].Members.Add(terrain);
            }
            foreach ((Transform root, List<OldTerrain> members) in groups)
            {
                if (members.Count == 0) continue;

                LoogaTerrainSurface surface = MostUsed(members.Where(item => item.Surface).Select(item => item.Surface._surface));
                world.Groups.Add(new LoogaTerrain.Group
                {
                    Root = root,
                    Surface = surface == world.Surface ? null : surface,
                    Plants = members.Any(item => item.Plants && item.Plants.enabled),
                    VirtualTexture = members.Any(item => item.Cache && item.Cache.enabled),
                    CastShadows = members.Any(item => item.Renderer && CastsShadows(item.Renderer)),
                    Collider = members.Any(item => item.Terrain.TryGetComponent(out TerrainCollider collider) && collider.enabled)
                });
            }
        }

        private static void Convert(OldTerrain old)
        {
            var data = new LoogaTerrainTileData();
            if (old.Surface)
            {
                data.ControlMaps = old.Surface._controlMaps;
                data.NativeBasemapDistance = old.Surface._restoreBasemapDistance;
            }
            if (old.Renderer)
            {
                data.SurfaceMaterial = old.Renderer._surfaceMaterial;
            }
            if (old.Cache)
            {
                data.PageProducer = old.Cache._pageProducer;
            }
            if (old.Plants && !string.IsNullOrEmpty(old.Plants._worldSourceId))
            {
                data.WorldSourceId = old.Plants._worldSourceId;
            }
            LoogaTerrainTile.GetOrAdd(old.Terrain.gameObject).SetData(data);
            foreach (MonoBehaviour component in new MonoBehaviour[] { old.Plants, old.Cache, old.Surface, old.Renderer })
            {
                if (component)
                {
                    Object.DestroyImmediate(component);
                }
            }
        }

        private static OldTerrain Read(UnityEngine.Terrain terrain)
        {
            return new OldTerrain
            {
                Terrain = terrain,
                Renderer = terrain.GetComponent<LegacyTerrainRenderer>(),
                Surface = terrain.GetComponent<LegacySurfaceBinding>(),
                Cache = terrain.GetComponent<LegacyVirtualTexture>(),
                Plants = terrain.GetComponent<LegacyVegetationProvider>()
            };
        }

        private static TerrainDetailSettings ReadDetail(LegacyTerrainRenderer renderer)
        {
            TerrainRendererSettings shared = renderer._settings;
            return new TerrainDetailSettings
            {
                ErrorPixels = shared ? shared.ErrorPixels : renderer._errorPixels,
                ShadowErrorTexels = shared ? shared.ShadowErrorTexels : renderer._shadowErrorTexels
            };
        }

        private static bool CastsShadows(LegacyTerrainRenderer renderer)
        {
            return renderer._settings ? renderer._settings.CastShadows : renderer._castShadows;
        }

        private static TerrainPlantSettings ReadPlants(LegacyVegetationProvider plants)
        {
            return new TerrainPlantSettings
            {
                ShadowDistance = plants._shadowDistance,
                MinimumShadowLod = plants._minimumShadowLod,
                Streaming = plants._streaming,
                PrefetchMargin = plants._prefetchMargin,
                CellsPerUpdate = plants._cellsPerUpdate,
                ResidentCellLimit = plants._residentCellLimit,
                InstanceLimit = plants._instanceLimit,
                Budget = plants._streamingBudget,
                VisibilityMode = plants._visibilityMode,
                MaterialProfile = plants._materialProfile,
                GeneratedDetails = plants._generatedDetails,
                DetailBackend = plants._detailGenerationBackend,
                GeneratedDetailLimit = plants._generatedDetailLimit
            };
        }

        private static T MostUsed<T>(IEnumerable<T> items) where T : Object
        {
            return items.Where(item => item).GroupBy(item => item).OrderByDescending(group => group.Count())
                .Select(group => group.Key).FirstOrDefault();
        }

        private static List<T> Find<T>(GameObject[] roots) where T : Component
        {
            return roots.SelectMany(root => root.GetComponentsInChildren<T>(true)).ToList();
        }

        // Play mode and player builds also load scenes that nobody opened since the change.
        private sealed class SceneUpgrade : IProcessSceneWithReport
        {
            // Before the other scene steps, which read the tiles.
            public int callbackOrder => -1000;

            public void OnProcessScene(Scene scene, BuildReport report)
            {
                Upgrade(scene, out _);
            }
        }
    }
}
