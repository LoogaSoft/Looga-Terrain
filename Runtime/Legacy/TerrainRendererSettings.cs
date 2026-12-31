using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Former asset with the detail values of a group of terrains. <see cref="LoogaTerrain"/> holds these values now.
    /// LoogaTerrainUpgrade reads the asset of an old scene.
    /// </summary>
    internal sealed class TerrainRendererSettings : ScriptableObject
    {
        [SerializeField, Range(8, 128)] private int _patchCount = 64;
        [SerializeField, Range(0.25f, 16f)] private float _errorPixels = 2f;
        [SerializeField] private bool _frustumCulling = true;
        [SerializeField] private bool _castShadows = true;
        [SerializeField, Range(0.25f, 8f)] private float _shadowErrorTexels = 1f;
        [SerializeField] private bool _batchSurfaceDraws = true;
        [SerializeField, Range(2, 16)] private int _minimumSurfaceBatchTiles = 4;

        public int PatchCount => _patchCount;
        public float ErrorPixels => _errorPixels;
        public bool FrustumCulling => _frustumCulling;
        public bool CastShadows => _castShadows;
        public float ShadowErrorTexels => _shadowErrorTexels;
        public bool BatchSurfaceDraws => _batchSurfaceDraws;
        public int MinimumSurfaceBatchTiles => _minimumSurfaceBatchTiles;
    }
}
