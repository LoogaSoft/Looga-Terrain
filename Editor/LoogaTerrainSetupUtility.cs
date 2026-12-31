using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using LoogaSoft.Instancing;
using LoogaSoft.Instancing.Universal;
using LoogaSoft.Terrain.Stamps.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using UnityEngine.SceneManagement;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>Connects the terrains and cameras of a scene to its <see cref="LoogaTerrain"/>.</summary>
    public static class LoogaTerrainSetupUtility
    {
        private const string PackagePath = "Packages/com.loogasoft.loogaterrain";

        /// <summary>Adds a Looga Terrain to the active scene, or takes the one it has, and connects all terrains.</summary>
        [MenuItem("GameObject/Looga/Looga Terrain", false, 10)]
        public static void CreateAndConfigure()
        {
            Scene scene = SceneManager.GetActiveScene();
            LoogaTerrain world = scene.GetRootGameObjects()
                .Select(root => root.GetComponentInChildren<LoogaTerrain>(true)).FirstOrDefault(item => item);
            if (!world)
            {
                var owner = new GameObject("Looga Terrain");
                SceneManager.MoveGameObjectToScene(owner, scene);
                Undo.RegisterCreatedObjectUndo(owner, "Create Looga Terrain");
                world = Undo.AddComponent<LoogaTerrain>(owner);
            }
            Selection.activeObject = world.gameObject;
            Configure(world);
        }

        /// <summary>
        /// Connects all terrains of the scene. Terrain data, source materials and the settings of the component do not
        /// change. A second call changes nothing. Returns a report.
        /// </summary>
        public static string Configure(LoogaTerrain world)
        {
            if (!world) throw new ArgumentNullException(nameof(world));
            if (!world.gameObject.scene.IsValid()) throw new InvalidOperationException("The component must be in a loaded scene.");

            int undoGroup = Undo.GetCurrentGroup();
            Undo.SetCurrentGroupName("Set Up Looga Terrain");
            var context = new LoogaTerrainSetupContext(world);
            List<UnityEngine.Terrain> terrains = world.FindInScene<UnityEngine.Terrain>();
            string moved = string.Empty;
            HierarchySafeUndo.Change(world, "Set Up Looga Terrain", () =>
            {
                AssignPackageAssets(world, context);
                if (world.UseVirtualTexture && !world.VirtualTextureSettings)
                {
                    world.VirtualTextureSettings = GetOrCreateVirtualTextureSettings(world.GeneratedAssetFolder, context);
                }
                AddMissingGroups(world, terrains);
                moved = LoogaTerrainUpgrade.MoveFeatures(world, true);
            });
            List<LoogaTerrainSetupExtension> extensions = LoadExtensions(context);
            foreach (UnityEngine.Terrain terrain in terrains)
            {
                ConfigureTerrain(terrain, extensions, context);
            }
            int cameras = ConfigureCameras(world, context);
            world.Apply();

            EditorSceneManager.MarkSceneDirty(world.gameObject.scene);
            Undo.CollapseUndoOperations(undoGroup);
            string summary = terrains.Count + " terrains and " + cameras + " cameras use Looga Terrain.";
            if (moved.Length > 0)
            {
                summary += " Moved from other objects: " + moved + ".";
            }
            return context.Messages.Count == 0 ? summary : summary + "\n\n" + string.Join("\n", context.Messages);
        }

        /// <summary>
        /// Adds the camera components and the renderer feature that the enabled camera options need. Disabled options keep
        /// their components, switched off.
        /// </summary>
        internal static int ConfigureCameras(LoogaTerrain world, LoogaTerrainSetupContext context)
        {
            List<Camera> cameras = world.ResolveCameras();
            foreach (Camera camera in cameras)
            {
                if (world.HideBehindHills)
                {
                    LoogaTerrainSetupContext.GetOrAdd<TerrainOcclusionCamera>(camera.gameObject);
                }
                if (world.WaterDepthForCameras)
                {
                    LoogaTerrainSetupContext.GetOrAdd<TerrainWaterCamera>(camera.gameObject);
                }
            }
            if (world.HideBehindHills)
            {
                AddDepthFeature(world, cameras, context);
            }
            return cameras.Count;
        }

        /// <summary>
        /// Makes a flat terrain beside the last one, with the same size and resolutions, and connects it. The terrain data
        /// is saved beside the terrain data of the last terrain. Returns a report.
        /// </summary>
        public static string AddTerrain(LoogaTerrain world)
        {
            UnityEngine.Terrain last = world.FindInScene<UnityEngine.Terrain>()
                .LastOrDefault(item => item.terrainData && item.transform.IsChildOf(world.transform));
            TerrainData model = last ? last.terrainData : null;
            string folder = model && AssetDatabase.Contains(model)
                ? Path.GetDirectoryName(AssetDatabase.GetAssetPath(model))?.Replace('\\', '/') : world.GeneratedAssetFolder;
            CreateFolder(folder);
            var data = new TerrainData
            {
                heightmapResolution = model ? model.heightmapResolution : 1025,
                alphamapResolution = model ? model.alphamapResolution : 1024,
                size = model ? model.size : new Vector3(1000f, 600f, 1000f),
                terrainLayers = model ? model.terrainLayers : Array.Empty<TerrainLayer>()
            };
            AssetDatabase.CreateAsset(data, AssetDatabase.GenerateUniqueAssetPath(folder + "/Terrain.asset"));
            GameObject owner = UnityEngine.Terrain.CreateTerrainGameObject(data);
            owner.name = data.name;
            Transform parent = last ? last.transform.parent : world.transform;
            owner.transform.SetParent(parent, false);
            owner.transform.position = last ? FindFreePlace(world, last) : parent.position;
            Undo.RegisterCreatedObjectUndo(owner, "Add Terrain");
            Selection.activeObject = owner;
            Configure(world);
            return "Added " + owner.name + " to " + parent.name + ".";
        }

        // The first place in the row of the terrain, toward positive X, without another terrain.
        private static Vector3 FindFreePlace(LoogaTerrain world, UnityEngine.Terrain terrain)
        {
            float step = terrain.terrainData.size.x;
            Vector3 place = terrain.transform.position;
            List<Vector3> used = world.FindInScene<UnityEngine.Terrain>().Select(item => item.transform.position).ToList();
            do
            {
                place.x += step;
            }
            while (used.Any(item => Mathf.Abs(item.x - place.x) < step * 0.5f && Mathf.Abs(item.z - place.z) < step * 0.5f));
            return place;
        }

        /// <summary>Assigns the shaders of the package, so that a player build contains them.</summary>
        internal static void AssignPackageAssets(LoogaTerrain world, LoogaTerrainSetupContext context)
        {
            var selection = AssetDatabase.LoadAssetAtPath<ComputeShader>(PackagePath + "/Runtime/Shaders/TerrainSelection.compute");
            var shadows = AssetDatabase.LoadAssetAtPath<Shader>(
                PackagePath + "/Runtime/Shaders/Resources/TerrainBatchedShadows.shader");
            if (!selection)
            {
                context?.AddError("TerrainSelection.compute is unavailable.");
            }
            world.SetRenderingAssets(selection, shadows);
        }

        // A group with the parent object takes terrains that are not below the component.
        private static void AddMissingGroups(LoogaTerrain world, List<UnityEngine.Terrain> terrains)
        {
            foreach (UnityEngine.Terrain terrain in terrains)
            {
                if (world.Contains(terrain.transform)) continue;

                Transform parent = terrain.transform.parent;
                world.Groups.Add(new LoogaTerrain.Group { Root = parent ? parent : terrain.transform });
            }
        }

        private static void ConfigureTerrain(UnityEngine.Terrain terrain, List<LoogaTerrainSetupExtension> extensions,
            LoogaTerrainSetupContext context)
        {
            LoogaTerrainTile tile = LoogaTerrainSetupContext.GetOrAdd<LoogaTerrainTile>(terrain.gameObject);
            // A Looga surface needs no material for each terrain.
            if (context.World.FindSurface(terrain.transform)) return;

            LoogaTerrainSetupExtension owner = extensions.Find(extension => extension.HandlesSurface(terrain));
            Material pageProducer = null;
            string diagnostic = null;
            Material surface = owner == null ? GetOrCreateSurface(context.World.GeneratedAssetFolder)
                : owner.TryCreateSurface(terrain, context, out Material created, out pageProducer, out diagnostic) ? created : null;
            if (!surface)
            {
                context.AddWarning(terrain, diagnostic ?? "The terrain has no Looga surface. Unity draws it.");
            }
            else if (!pageProducer && surface.FindPass("LoogaVTBake") >= 0)
            {
                pageProducer = surface;
            }
            Undo.RecordObject(tile, "Set Up Looga Terrain");
            tile.Data.SurfaceMaterial = surface;
            tile.Data.PageProducer = pageProducer;
            EditorUtility.SetDirty(tile);
            if (surface)
            {
                owner?.ConfigureTerrain(tile, context);
            }
        }

        private static List<LoogaTerrainSetupExtension> LoadExtensions(LoogaTerrainSetupContext context)
        {
            var extensions = new List<LoogaTerrainSetupExtension>();
            foreach (Type type in TypeCache.GetTypesDerivedFrom<LoogaTerrainSetupExtension>())
            {
                if (type.IsAbstract) continue;
                try
                {
                    extensions.Add((LoogaTerrainSetupExtension)Activator.CreateInstance(type));
                }
                catch (Exception exception)
                {
                    context.AddWarning(type.Name + " could not start: " + exception.Message);
                }
            }
            extensions.Sort((left, right) => left.Order.CompareTo(right.Order));
            return extensions;
        }

        private static void AddDepthFeature(LoogaTerrain world, List<Camera> cameras, LoogaTerrainSetupContext context)
        {
            ScriptableRendererData rendererData = ResolveRendererData(world, cameras, context);
            if (!rendererData) return;

            if (world.RendererData != rendererData)
            {
                world.RendererData = rendererData;
                EditorUtility.SetDirty(world);
            }
            if (rendererData.rendererFeatures.OfType<InstanceOcclusionRendererFeature>().Any()) return;

            Undo.RecordObject(rendererData, "Add Looga Visibility Feature");
            var feature = ScriptableObject.CreateInstance<InstanceOcclusionRendererFeature>();
            feature.name = "Looga Temporal Hi-Z";
            AssetDatabase.AddObjectToAsset(feature, rendererData);
            rendererData.rendererFeatures.Add(feature);
            feature.Create();
            EditorUtility.SetDirty(rendererData);
            EditorUtility.SetDirty(feature);
            AssetDatabase.SaveAssetIfDirty(rendererData);
        }

        private static ScriptableRendererData ResolveRendererData(LoogaTerrain world, List<Camera> cameras,
            LoogaTerrainSetupContext context)
        {
            if (world.RendererData) return world.RendererData;

            var pipeline = QualitySettings.renderPipeline as UniversalRenderPipelineAsset;
            pipeline ??= GraphicsSettings.defaultRenderPipeline as UniversalRenderPipelineAsset;
            if (!pipeline)
            {
                context.AddWarning("The project has no active URP asset. Terrain behind hills still draws.");
                return null;
            }
            var serialized = new SerializedObject(pipeline);
            SerializedProperty list = serialized.FindProperty("m_RendererDataList");
            int index = serialized.FindProperty("m_DefaultRendererIndex")?.intValue ?? 0;
            if (cameras.Count > 0 && cameras[0].TryGetComponent(out UniversalAdditionalCameraData cameraData))
            {
                SerializedProperty cameraIndex = new SerializedObject(cameraData).FindProperty("m_RendererIndex");
                if (cameraIndex != null && cameraIndex.intValue >= 0)
                {
                    index = cameraIndex.intValue;
                }
            }
            if (list == null || index < 0 || index >= list.arraySize)
            {
                context.AddWarning("The URP renderer of the camera was not found. Assign the renderer in the Rendering tab.");
                return null;
            }
            return list.GetArrayElementAtIndex(index).objectReferenceValue as ScriptableRendererData;
        }

        private static Material GetOrCreateSurface(string folder)
        {
            string path = folder + "/Looga Terrain Surface.mat";
            var material = AssetDatabase.LoadAssetAtPath<Material>(path);
            if (material) return material;

            var shader = AssetDatabase.LoadAssetAtPath<Shader>(PackagePath + "/Runtime/Shaders/TerrainLit.shader");
            if (!shader) return null;

            CreateFolder(folder);
            material = new Material(shader) { name = "Looga Terrain Surface", enableInstancing = true };
            AssetDatabase.CreateAsset(material, path);
            return material;
        }

        private static VirtualTextureSettings GetOrCreateVirtualTextureSettings(string folder, LoogaTerrainSetupContext context)
        {
            string path = folder + "/Looga Terrain Virtual Texture Settings.asset";
            var settings = AssetDatabase.LoadAssetAtPath<VirtualTextureSettings>(path);
            if (settings) return settings;

            const string ShaderPath = PackagePath + "/Runtime/Shaders/VirtualTexturing/";
            var feedback = AssetDatabase.LoadAssetAtPath<Shader>(ShaderPath + "VirtualTextureFeedback.shader");
            if (!feedback)
            {
                context.AddError("The feedback shader of the virtual texture is unavailable.");
                return null;
            }
            settings = ScriptableObject.CreateInstance<VirtualTextureSettings>();
            settings.name = "Looga Terrain Virtual Texture Settings";
            settings.Configure(feedback);
            settings.ConfigureOptimizations(
                AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath + "VirtualTextureCompression.compute"), true, true);
            settings.ConfigureFeedbackCompaction(
                AssetDatabase.LoadAssetAtPath<ComputeShader>(ShaderPath + "VirtualTextureCompact.compute"));
            CreateFolder(folder);
            AssetDatabase.CreateAsset(settings, path);
            return settings;
        }

        private static void CreateFolder(string folder)
        {
            Directory.CreateDirectory(folder);
            AssetDatabase.ImportAsset(folder, ImportAssetOptions.ForceSynchronousImport);
        }
    }
}
