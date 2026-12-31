using System;
using LoogaSoft.Instancing;
using LoogaSoft.Terrain.Instances;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Saved data of the former TerrainVegetationProvider component. LoogaTerrainUpgrade moves it to <see cref="LoogaTerrain"/>
    /// and removes the component. The script file keeps the GUID of the former script.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class LegacyVegetationProvider : MonoBehaviour
    {
        public int _instanceLimit = 250000;
        public InstanceMaterialProfile _materialProfile;
        public string _worldSourceId;
        public InstanceVisibilityMode _visibilityMode;
        public VegetationSettings _vegetationSettings;
        public float _shadowDistance = 1000f;
        public int _minimumShadowLod;
        public bool _streaming;
        public Transform[] _observers = Array.Empty<Transform>();
        public float _prefetchMargin = 32f;
        public int _cellsPerUpdate = 4;
        public int _residentCellLimit = 256;
        public bool _generatedDetails;
        public DetailGenerationBackend _detailGenerationBackend = DetailGenerationBackend.Compute;
        public int _generatedDetailLimit = 262144;
        public VegetationStreamingBudget _streamingBudget = VegetationStreamingBudget.Default;
    }
}
