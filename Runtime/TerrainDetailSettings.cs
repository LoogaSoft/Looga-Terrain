using System;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>Detail of the terrain renderer. All terrains of a world share one value.</summary>
    [Serializable]
    public struct TerrainDetailSettings
    {
        [Tooltip("Largest projected height error, in pixels. Larger values draw coarser terrain.")]
        [Range(0.25f, 16f)] public float ErrorPixels;
        [Tooltip("Largest height error of the shadow patches, in shadow texels of each shadow split. Larger values " +
                 "draw coarser shadow geometry.")]
        [Range(0.25f, 8f)] public float ShadowErrorTexels;

        /// <summary>Values for a new world.</summary>
        public static TerrainDetailSettings Default => new()
        {
            ErrorPixels = 2f,
            ShadowErrorTexels = 1f
        };

        /// <summary>Returns the settings with each value in its valid range.</summary>
        public TerrainDetailSettings Normalized()
        {
            TerrainDetailSettings result = this;
            result.ErrorPixels = Mathf.Clamp(ErrorPixels, 0.25f, 16f);
            result.ShadowErrorTexels = Mathf.Clamp(ShadowErrorTexels, 0.25f, 8f);
            return result;
        }
    }
}
