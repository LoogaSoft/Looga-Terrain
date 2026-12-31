using System;
using LoogaSoft.Terrain.Instances;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace LoogaSoft.Terrain
{
    /// <summary>A former group of terrains with shared renderer settings.</summary>
    [Serializable]
    internal struct LegacyTerrainGroup
    {
        public Transform _root;
        public TerrainRendererSettings _settings;
    }

    /// <summary>
    /// Saved data of the former LoogaWorldController component. LoogaTerrainUpgrade moves it to <see cref="LoogaTerrain"/>
    /// and removes the component. The script file keeps the GUID of the former script.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class LegacyWorldController : MonoBehaviour
    {
        public bool _renderTerrain = true;
        public bool _renderVegetation = true;
        public TerrainRendererSettings _terrainSettings;
        public LegacyTerrainGroup[] _terrainGroups = Array.Empty<LegacyTerrainGroup>();
        public VegetationSettings _vegetationSettings;
        public bool _previewVegetationInEditor;
        public bool _useTerrainVirtualTexturing;
        public VirtualTextureSettings _virtualTextureSettings;
        public bool _configureVisibility = true;
        public bool _useHiZ = true;
        public bool _configureWaterCameras = true;
        public string _generatedAssetFolder = "Assets/Looga/Generated/Terrain";
        public Camera[] _cameras = Array.Empty<Camera>();
        public ScriptableRendererData _rendererData;
    }
}
