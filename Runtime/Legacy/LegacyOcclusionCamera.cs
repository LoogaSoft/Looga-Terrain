using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// The former TerrainOcclusionCamera component. The renderer now hides terrain behind hills for each game camera.
    /// LoogaTerrainUpgrade removes the component. The script file keeps the GUID of the former script.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class LegacyOcclusionCamera : MonoBehaviour
    {
    }
}
