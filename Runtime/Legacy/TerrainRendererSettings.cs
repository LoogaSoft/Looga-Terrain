using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Former asset with the detail values of a group of terrains. <see cref="LoogaTerrain"/> holds these values now.
    /// LoogaTerrainUpgrade reads the asset of an old scene.
    /// </summary>
    internal sealed class TerrainRendererSettings : ScriptableObject
    {
        [SerializeField, Range(0.25f, 16f)] private float _errorPixels = 2f;
        [SerializeField] private bool _castShadows = true;
        [SerializeField, Range(0.25f, 8f)] private float _shadowErrorTexels = 1f;

        public float ErrorPixels => _errorPixels;
        public bool CastShadows => _castShadows;
        public float ShadowErrorTexels => _shadowErrorTexels;
    }
}
