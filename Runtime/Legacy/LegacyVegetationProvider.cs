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
        public InstanceMaterialProfile _materialProfile;
        public string _worldSourceId;
        public VegetationSettings _vegetationSettings;
        public float _shadowDistance = 1000f;
    }
}
