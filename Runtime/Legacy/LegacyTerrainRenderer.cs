using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Saved data of the former TerrainRenderer component. LoogaTerrainUpgrade moves it to <see cref="LoogaTerrain"/>
    /// and removes the component. The script file keeps the GUID of the former script.
    /// </summary>
    [AddComponentMenu("")]
    internal sealed class LegacyTerrainRenderer : MonoBehaviour
    {
        public ComputeShader _selectionCompute;
        public Material _surfaceMaterial;
        public Shader _shadowShader;
        public TerrainRendererSettings _settings;
        public int _patchCount = 64;
        public float _errorPixels = 2f;
        public bool _frustumCulling = true;
        public bool _castShadows = true;
        public bool _batchSurfaceDraws = true;
        public int _minimumSurfaceBatchTiles = 4;
        public float _shadowErrorTexels = 1f;
    }
}
