using System;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>Detail, culling and batching values of the terrain renderer. All terrains of a world share one value.</summary>
    [Serializable]
    public struct TerrainDetailSettings
    {
        [Tooltip("Largest projected height error, in pixels. Larger values draw coarser terrain.")]
        [Range(0.25f, 16f)] public float ErrorPixels;
        [Tooltip("Minimum patches along each terrain edge. A change builds the renderer resources again.")]
        [Range(8, 128)] public int PatchCount;
        public bool FrustumCulling;
        [Tooltip("Largest height error of the shadow patches, in shadow texels of each shadow split. Larger values " +
                 "draw coarser shadow geometry.")]
        [Range(0.25f, 8f)] public float ShadowErrorTexels;
        [Tooltip("Draw terrains with the same surface together.")]
        public bool BatchSurfaceDraws;
        [Range(2, 16)] public int MinimumBatchTiles;

        /// <summary>Values for a new world.</summary>
        public static TerrainDetailSettings Default => new()
        {
            ErrorPixels = 2f,
            PatchCount = 64,
            FrustumCulling = true,
            ShadowErrorTexels = 1f,
            BatchSurfaceDraws = true,
            MinimumBatchTiles = 4
        };

        /// <summary>Returns the settings with each value in its valid range.</summary>
        public TerrainDetailSettings Normalized()
        {
            TerrainDetailSettings result = this;
            result.ErrorPixels = Mathf.Clamp(ErrorPixels, 0.25f, 16f);
            result.PatchCount = Mathf.Clamp(Mathf.ClosestPowerOfTwo(PatchCount), 8, 128);
            result.ShadowErrorTexels = Mathf.Clamp(ShadowErrorTexels, 0.25f, 8f);
            result.MinimumBatchTiles = Mathf.Clamp(MinimumBatchTiles, 2, 16);
            return result;
        }
    }
}
