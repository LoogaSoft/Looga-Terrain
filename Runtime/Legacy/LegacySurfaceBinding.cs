using LoogaSoft.Terrain.Surface;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Saved data of the former LoogaTerrainSurfaceBinding component. LoogaTerrainUpgrade moves it to <see cref="LoogaTerrain"/>
    /// and removes the component. The script file keeps the GUID of the former script.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class LegacySurfaceBinding : MonoBehaviour
    {
        public LoogaTerrainSurface _surface;
        public float _restoreBasemapDistance = -1f;
        public bool _packControls = true;
        public LoogaControlMaps _controlMaps;
    }
}
