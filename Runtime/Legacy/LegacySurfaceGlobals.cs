using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Saved data of the former LoogaTerrainSurfaceGlobals component. LoogaTerrainUpgrade moves it to <see cref="LoogaTerrain"/>
    /// and removes the component. The script file keeps the GUID of the former script.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class LegacySurfaceGlobals : MonoBehaviour
    {
        public Texture2D _worldColorMap;
        public Vector4 _worldColorArea;
        public float _worldColorScale = 1f;
        public Texture2D _groundCoverMap;
        public Texture2D _groundCoverCanopy;
        public Vector4 _groundCoverArea;
        public float _groundCoverColorScale = 1f;
        public Color _bareCanopyColor = new(0.05f, 0.08f, 0.03f, 1f);
    }
}
