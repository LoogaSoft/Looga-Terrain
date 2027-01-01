using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Saved data of the former TerrainWaterCamera component. The water now asks each camera for its textures.
    /// LoogaTerrainUpgrade gives the camera its earlier options back and removes the component. The script file keeps the
    /// GUID of the former script.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class LegacyWaterCamera : MonoBehaviour
    {
        public CameraOverrideOption _previousDepth;
        public CameraOverrideOption _previousColor;
        public bool _captured;
    }
}
