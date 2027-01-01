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
        public float _errorPixels = 2f;
        public bool _castShadows = true;
        public float _shadowErrorTexels = 1f;
    }
}
