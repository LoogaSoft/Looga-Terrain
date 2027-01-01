using System;
using System.Collections.Generic;
using LoogaSoft.Instancing;
using LoogaSoft.Terrain.Instances;
using LoogaSoft.Terrain.Surface;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// The main control of the terrains in a scene. It holds all settings and switches each feature on or off. The
    /// terrains below it, and below the roots of its groups, take the settings through their
    /// <see cref="LoogaTerrainTile"/>.
    /// </summary>
    [ExecuteAlways, DisallowMultipleComponent]
    [AddComponentMenu("Looga/Terrain/Looga Terrain")]
    public sealed partial class LoogaTerrain : MonoBehaviour
    {
        /// <summary>The features of all terrains below one object. The first group that contains a terrain applies.</summary>
        [Serializable]
        public sealed class Group
        {
            [Tooltip("The group applies to all terrains below this object.")]
            public Transform Root;
            [Tooltip("Surface of these terrains. Empty: the surface of the world.")]
            public LoogaTerrainSurface Surface;
            public bool Plants = true;
            public bool VirtualTexture = true;
            public bool CastShadows = true;
            public bool Collider = true;
        }

        private static readonly List<LoogaTerrain> Active = new();

        /// <summary>The first active Looga Terrain, or null.</summary>
        public static LoogaTerrain Main => Active.Count > 0 ? Active[0] : null;

        // Terrains without a group use all features.
        private static readonly Group DefaultGroup = new();

        [SerializeField] private List<Group> _groups = new();

        [Header("Ground")]
        [SerializeField] private LoogaTerrainSurface _surface;
        [Tooltip("Read the 4 strongest layers of each texel from packed maps. They use a quarter of the memory.")]
        [SerializeField] private bool _packControls = true;
        [SerializeField] private bool _useVirtualTexture;
        [SerializeField] private VirtualTextureSettings _virtualTextureSettings;
        [Tooltip("Plants and rocks take the ground color from the stored ground pages.")]
        [SerializeField] private bool _shareGroundWithPlants = true;

        [Header("Plants")]
        [SerializeField] private bool _renderPlants = true;
        [Tooltip("Draw distances, shadows and detail of the plants.")]
        [SerializeField] private VegetationSettings _vegetationSettings;
        [Tooltip("Draw the Looga plants in the Scene view. Off: Unity draws the plants while you edit.")]
        [SerializeField] private bool _previewPlantsInEditor = true;
        [SerializeField] private TerrainPlantSettings _plantSettings = TerrainPlantSettings.Default;

        [Header("Placed Objects")]
        [Tooltip("No object of the object stamps draws beyond this distance, in meters.")]
        [SerializeField, Delayed] private float _objectDrawDistance = 1000f;
        [Tooltip("No object of the object stamps casts a shadow beyond this distance, in meters.")]
        [SerializeField, Delayed] private float _objectShadowDistance = 1000f;

        [Header("Rendering")]
        [SerializeField] private bool _renderTerrain = true;
        [SerializeField] private TerrainDetailSettings _detail = TerrainDetailSettings.Default;
        [Tooltip("Do not draw terrain that other terrain hides.")]
        [SerializeField] private bool _hideBehindHills = true;
        [Tooltip("The game cameras. Plants load around them. Empty: all base cameras of the scene.")]
        [SerializeField] private Camera[] _cameras = Array.Empty<Camera>();
        [Tooltip("Give the water the depth and color textures of the cameras.")]
        [SerializeField] private bool _waterDepthForCameras = true;

        // The setup assigns these. A player build needs the references.
        [SerializeField, HideInInspector] private ComputeShader _selectionCompute;
        [SerializeField, HideInInspector] private Shader _shadowShader;
        [SerializeField, HideInInspector] private ScriptableRendererData _rendererData;
        [Tooltip("Folder for the assets that the setup makes.")]
        [SerializeField, HideInInspector] private string _generatedAssetFolder = "Assets/Looga/Generated/Terrain";

        [NonSerialized] private TerrainGroundCache _groundCache;
        // Plants load around these. Apply finds the cameras again.
        [NonSerialized] private Transform[] _observers = Array.Empty<Transform>();
        [NonSerialized] private bool _applyQueued;

        /// <summary>The groups. Call <see cref="Apply()"/> after a change.</summary>
        public List<Group> Groups => _groups;

        /// <summary>The surface of the terrains whose group has no other surface.</summary>
        public LoogaTerrainSurface Surface
        {
            get => _surface;
            set => _surface = value;
        }

        public bool PackControls
        {
            get => _packControls;
            set => _packControls = value;
        }

        public bool UseVirtualTexture
        {
            get => _useVirtualTexture;
            set => _useVirtualTexture = value;
        }

        public VirtualTextureSettings VirtualTextureSettings
        {
            get => _virtualTextureSettings;
            set => _virtualTextureSettings = value;
        }

        /// <summary>True when plants and rocks take the ground color from the stored ground pages.</summary>
        public bool ShareGroundWithPlants
        {
            get => _shareGroundWithPlants;
            set => _shareGroundWithPlants = value;
        }

        public bool RenderPlants
        {
            get => _renderPlants;
            set => _renderPlants = value;
        }

        /// <summary>Draw distances, shadows and detail of the plants. <see cref="SetVegetationSettings"/> assigns it.</summary>
        public VegetationSettings VegetationSettings => _vegetationSettings;

        /// <summary>True when the Scene view draws the Looga plants.</summary>
        public bool PreviewPlantsInEditor
        {
            get => _previewPlantsInEditor;
            set => _previewPlantsInEditor = value;
        }

        public TerrainPlantSettings PlantSettings
        {
            get => _plantSettings;
            set => _plantSettings = value.Normalized();
        }

        /// <summary>The largest draw distance of the objects that the object stamps place, in meters.</summary>
        public float ObjectDrawDistance
        {
            get => _objectDrawDistance;
            set => _objectDrawDistance = Mathf.Max(1f, value);
        }

        /// <summary>The largest shadow distance of the objects that the object stamps place, in meters.</summary>
        public float ObjectShadowDistance
        {
            get => _objectShadowDistance;
            set => _objectShadowDistance = Mathf.Max(0f, value);
        }

        public bool RenderTerrain
        {
            get => _renderTerrain;
            set => _renderTerrain = value;
        }

        public TerrainDetailSettings Detail
        {
            get => _detail;
            set => _detail = value.Normalized();
        }

        /// <summary>True when terrain behind other terrain does not draw.</summary>
        public bool HideBehindHills
        {
            get => _hideBehindHills;
            set => _hideBehindHills = value;
        }

        /// <summary>The assigned cameras. Empty: all base cameras of the scene.</summary>
        public Camera[] Cameras
        {
            get => _cameras;
            set => _cameras = value == null ? Array.Empty<Camera>() : (Camera[])value.Clone();
        }

        public bool WaterDepthForCameras
        {
            get => _waterDepthForCameras;
            set => _waterDepthForCameras = value;
        }

        /// <summary>The renderer that holds the depth feature of <see cref="HideBehindHills"/>.</summary>
        public ScriptableRendererData RendererData
        {
            get => _rendererData;
            set => _rendererData = value;
        }

        /// <summary>The folder for the assets that the setup makes. It must be below Assets.</summary>
        public string GeneratedAssetFolder
        {
            get => _generatedAssetFolder;
            set
            {
                string folder = value?.Replace('\\', '/').TrimEnd('/');
                if (string.IsNullOrEmpty(folder) || !folder.StartsWith("Assets/", StringComparison.Ordinal) ||
                    folder.Contains(".."))
                {
                    throw new ArgumentException("The folder must be below Assets.", nameof(value));
                }
                _generatedAssetFolder = folder;
            }
        }

        /// <summary>The state of the ground pages that plants read, or null when they are not shared.</summary>
        public TerrainGroundCache GroundCache => _groundCache;

        #region Built-in
        private void OnEnable()
        {
            Active.Add(this);
            if (Application.isPlaying && _vegetationSettings)
            {
                ApplyToInstanceSources(_vegetationSettings, new List<Action>());
            }
            ApplyCameras();
            ApplyFeatures(true);
            ApplyPlacedObjects();
            ConnectTiles();
            ApplyGroundCache();
        }

        private void LateUpdate()
        {
            UpdateFeatures();
        }

        private void OnDisable()
        {
            Active.Remove(this);
            ApplyFeatures(false);
            _groundCache?.Stop();
            _groundCache = null;
            ConnectTiles();
        }

        private void OnValidate()
        {
            _detail = _detail.Normalized();
            _plantSettings = _plantSettings.Normalized();
            ObjectDrawDistance = _objectDrawDistance;
            ObjectShadowDistance = _objectShadowDistance;
            _grades.Normalize();
            _covering.Normalize();
            QueueApply();
        }
        #endregion

        /// <summary>Finds the enabled world that contains a terrain, or null.</summary>
        public static LoogaTerrain Find(Transform terrain)
        {
            foreach (LoogaTerrain world in Active)
            {
                if (world.Contains(terrain)) return world;
            }
            return null;
        }

        /// <summary>True when the terrain is below this object or below the root of a group.</summary>
        public bool Contains(Transform terrain)
        {
            return terrain.IsChildOf(transform) || FindGroup(terrain) != null;
        }

        /// <summary>Gets the first group whose root contains the terrain, or null.</summary>
        public Group FindGroup(Transform terrain)
        {
            foreach (Group group in _groups)
            {
                if (group.Root && terrain.IsChildOf(group.Root)) return group;
            }
            return null;
        }

        /// <summary>Gets the surface that a terrain uses, or null.</summary>
        public LoogaTerrainSurface FindSurface(Transform terrain)
        {
            Group group = FindGroup(terrain);
            return group != null && group.Surface ? group.Surface : _surface;
        }

        /// <summary>Applies the settings to all terrains. Values that did not change cost almost nothing.</summary>
        public void Apply()
        {
            if (!isActiveAndEnabled) return;

            ApplyCameras();
            ApplyFeatures(true);
            UpdateFeatures();
            ApplyPlacedObjects();
            // A changed group can add terrains or remove them.
            ConnectTiles();
            ApplyGroundCache();
        }

        /// <summary>
        /// Gives the settings of the placed objects to the instance set on this object. A stamp world makes the set and
        /// fills it.
        /// </summary>
        internal void ApplyPlacedObjects()
        {
            if (!TryGetComponent(out InstanceSet set)) return;

            set.SetDistances(_objectDrawDistance, _objectShadowDistance);
            if (_vegetationSettings && set.QualitySource != _vegetationSettings)
            {
                set.SetQualitySource(_vegetationSettings);
            }
        }

        /// <summary>Assigns the rendering assets of the package. The setup calls this.</summary>
        internal void SetRenderingAssets(ComputeShader selectionCompute, Shader shadowShader)
        {
            _selectionCompute = selectionCompute;
            _shadowShader = shadowShader;
        }

        /// <summary>
        /// Assigns the plant settings to the terrains and to the InstanceSets and InstanceContainers of the scene. A
        /// failed assignment restores the earlier settings of all of them.
        /// </summary>
        public void SetVegetationSettings(VegetationSettings settings)
        {
            VegetationSettings previous = _vegetationSettings;
            var restore = new List<Action>();
            try
            {
                ApplyToInstanceSources(settings, restore);
                _vegetationSettings = settings;
                Apply();
            }
            catch
            {
                foreach (Action action in restore)
                {
                    action();
                }
                _vegetationSettings = previous;
                Apply();
                throw;
            }
        }

        /// <summary>Gets the game cameras: the assigned cameras, or all base cameras of the scene.</summary>
        public List<Camera> ResolveCameras()
        {
            var cameras = new List<Camera>();
            foreach (Camera camera in _cameras)
            {
                if (camera && !cameras.Contains(camera))
                {
                    cameras.Add(camera);
                }
            }
            if (cameras.Count > 0) return cameras;

            foreach (Camera camera in FindInScene<Camera>())
            {
                if (camera.TryGetComponent(out UniversalAdditionalCameraData data) &&
                    data.renderType != CameraRenderType.Base) continue;
                cameras.Add(camera);
            }
            return cameras;
        }

        /// <summary>Finds the components of a type in the scene of this object, including inactive objects.</summary>
        public List<T> FindInScene<T>() where T : Component
        {
            var components = new List<T>();
            var scene = gameObject.scene;
            if (!scene.IsValid() || !scene.isLoaded) return components;

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                components.AddRange(root.GetComponentsInChildren<T>(true));
            }
            return components;
        }

        internal void Apply(LoogaTerrainTile tile)
        {
            Group assigned = FindGroup(tile.transform);
            Group group = assigned ?? DefaultGroup;
            LoogaTerrainSurface surface = FindSurface(tile.transform);
            LoogaTerrainTileData data = tile.Data;

            tile.Surface.PackControls = _packControls;
            tile.Surface.SetSurface(surface);
            tile.Surface.Enabled = surface;

            tile.Renderer.SetAssets(_selectionCompute, data.SurfaceMaterial, _shadowShader);
            tile.Renderer.Settings = _detail;
            tile.Renderer.SetShadowCasting(group.CastShadows);
            tile.Renderer.Enabled = _renderTerrain;

            tile.VirtualTexture.Configure(_virtualTextureSettings, data.PageProducer);
            tile.VirtualTexture.Enabled = _renderTerrain && _useVirtualTexture && group.VirtualTexture &&
                (surface || data.PageProducer);

            tile.Plants.Configure(_plantSettings, _observers);
            tile.Plants.SetVegetationSettings(_vegetationSettings);
            tile.Plants.Enabled = _renderPlants && group.Plants;

            if (assigned != null && tile.TryGetComponent(out TerrainCollider terrainCollider) &&
                terrainCollider.enabled != group.Collider)
            {
                terrainCollider.enabled = group.Collider;
            }
        }

        // Each enabled tile looks for its world again and takes the settings.
        private static void ConnectTiles()
        {
            IReadOnlyList<LoogaTerrainTile> tiles = LoogaTerrainTile.ActiveTiles;
            for (int index = 0; index < tiles.Count; index++)
            {
                tiles[index].Connect();
            }
        }

        private void ApplyCameras()
        {
            List<Camera> cameras = ResolveCameras();
            _observers = new Transform[cameras.Count];
            for (int index = 0; index < _observers.Length; index++)
            {
                Camera camera = cameras[index];
                _observers[index] = camera.transform;
                if (camera.TryGetComponent(out TerrainOcclusionCamera occlusion) && occlusion.enabled != _hideBehindHills)
                {
                    occlusion.enabled = _hideBehindHills;
                }
                if (camera.TryGetComponent(out TerrainWaterCamera water) && water.enabled != _waterDepthForCameras)
                {
                    water.enabled = _waterDepthForCameras;
                }
            }
        }

        private void ApplyGroundCache()
        {
            bool share = _renderTerrain && _useVirtualTexture && _shareGroundWithPlants;
            if (share && _groundCache == null)
            {
                _groundCache = new TerrainGroundCache();
                _groundCache.Start();
            }
            else if (!share && _groundCache != null)
            {
                _groundCache.Stop();
                _groundCache = null;
            }
        }

        // Unity calls OnValidate during serialization. The parts change materials and buffers, so they wait one update.
        internal void QueueApply()
        {
#if UNITY_EDITOR
            if (_applyQueued || !isActiveAndEnabled) return;

            _applyQueued = true;
            UnityEditor.EditorApplication.delayCall += () =>
            {
                _applyQueued = false;
                if (this)
                {
                    Apply();
                }
            };
#endif
        }

        // Adds an action for each changed source, which gives it the earlier settings.
        private void ApplyToInstanceSources(VegetationSettings settings, List<Action> restore)
        {
            foreach (InstanceSet set in FindInScene<InstanceSet>())
            {
                ScriptableObject previous = set.QualitySource;
                if (previous == settings) continue;

                set.SetQualitySource(settings);
                restore.Add(() => set.SetQualitySource(previous));
            }
            foreach (InstanceContainer container in FindInScene<InstanceContainer>())
            {
                ScriptableObject previous = container.QualitySource;
                if (previous == settings) continue;

                container.SetQualitySource(settings);
                restore.Add(() => container.SetQualitySource(previous));
            }
        }
    }
}
