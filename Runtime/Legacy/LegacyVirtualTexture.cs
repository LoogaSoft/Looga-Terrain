using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Saved data of the former TerrainVirtualTexture component. LoogaTerrainUpgrade moves it to <see cref="LoogaTerrain"/>
    /// and removes the component. The script file keeps the GUID of the former script.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class LegacyVirtualTexture : MonoBehaviour
    {
        public VirtualTextureSettings _settings;
        public Material _pageProducer;
    }
}
