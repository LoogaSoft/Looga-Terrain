using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>Sets the uniforms of Shaders/StampFilters.hlsl. The texture and placement passes share them.</summary>
    internal static class StampFilterBinding
    {
        private static readonly int TileToStampId = Shader.PropertyToID("_TileToStamp");
        private static readonly int NoiseTransformId = Shader.PropertyToID("_NoiseTransform");
        private static readonly int TerrainSizeXZId = Shader.PropertyToID("_TerrainSizeXZ");
        private static readonly int RealHeightId = Shader.PropertyToID("_RealHeight");
        private static readonly int HeightmapId = Shader.PropertyToID("_Heightmap");
        private static readonly int SteepnessId = Shader.PropertyToID("_Steepness");
        private static readonly int SampleStepId = Shader.PropertyToID("_SampleStep");
        private static readonly int WeightId = Shader.PropertyToID("_Weight");
        private static readonly int ClampFalloffTextureId = Shader.PropertyToID("_ClampFalloffTexture");
        private static readonly int BreakTextureRepeatId = Shader.PropertyToID("_BreakTextureRepeat");
        private static readonly int UseHeightFilterId = Shader.PropertyToID("_UseHeightFilter");
        private static readonly int HeightFilterRangeId = Shader.PropertyToID("_HeightFilterRange");
        private static readonly int HeightFilterSmoothnessId = Shader.PropertyToID("_HeightFilterSmoothness");
        private static readonly int HeightFilterWeightId = Shader.PropertyToID("_HeightFilterWeight");
        private static readonly int HeightFilterNoiseTypeId = Shader.PropertyToID("_HeightFilterNoiseType");
        private static readonly int HeightFilterNoiseParamsId = Shader.PropertyToID("_HeightFilterNoiseParams");
        private static readonly int UseSlopeFilterId = Shader.PropertyToID("_UseSlopeFilter");
        private static readonly int SlopeFilterRangeId = Shader.PropertyToID("_SlopeFilterRange");
        private static readonly int SlopeFilterSmoothnessId = Shader.PropertyToID("_SlopeFilterSmoothness");
        private static readonly int SlopeFilterWeightId = Shader.PropertyToID("_SlopeFilterWeight");
        private static readonly int SlopeFilterNoiseTypeId = Shader.PropertyToID("_SlopeFilterNoiseType");
        private static readonly int SlopeFilterNoiseParamsId = Shader.PropertyToID("_SlopeFilterNoiseParams");
        private static readonly int SlopeFilterReachId = Shader.PropertyToID("_SlopeFilterReach");
        private static readonly int SlopeFilterReachFadeId = Shader.PropertyToID("_SlopeFilterReachFade");

        /// <summary>Sets the values of a tile that all stamps read.</summary>
        /// <param name="heights">Heights of the tile, or null when no stamp reads them.</param>
        /// <param name="steepness">Steepness map (TerrainFieldMaps.GetSteepness). Null turns the slope filters off.</param>
        internal static void SetTile(Material material, in StampTile tile, Texture heights, Texture steepness)
        {
            material.SetVector(NoiseTransformId, StampMapping.NoiseTransform(tile));
            material.SetVector(TerrainSizeXZId, new Vector2(tile.Size.x, tile.Size.z));
            material.SetFloat(RealHeightId, tile.RealHeight);
            material.SetTexture(HeightmapId, heights ? heights : Texture2D.blackTexture);
            material.SetTexture(SteepnessId, steepness ? steepness : Texture2D.blackTexture);
        }

        /// <summary>Sets the area and the weight of a stamp. The falloff has its own uniforms.</summary>
        internal static void SetStamp(Material material, in StampTile tile, Transform stamp, float weight,
            bool clampFalloffTexture, bool breakTextureRepeat = false)
        {
            material.SetMatrix(TileToStampId, StampMapping.TileToStamp(tile, stamp));
            material.SetFloat(WeightId, weight);
            material.SetInteger(ClampFalloffTextureId, clampFalloffTexture ? 1 : 0);
            material.SetInteger(BreakTextureRepeatId, breakTextureRepeat ? 1 : 0);
        }

        /// <summary>Sets the distance between two samples of the pass, as a tile position.</summary>
        internal static void SetSampleStep(Material material, float x, float z)
        {
            material.SetVector(SampleStepId, new Vector2(x, z));
        }

        internal static void SetHeightFilter(Material material, in StampTile tile, StampRangeFilter filter, bool available)
        {
            material.SetInteger(UseHeightFilterId, filter.Enabled && available ? 1 : 0);
            material.SetVector(HeightFilterRangeId, filter.Range / tile.RealHeight);
            material.SetVector(HeightFilterSmoothnessId, filter.Smoothness / tile.RealHeight);
            material.SetFloat(HeightFilterWeightId, filter.Weight);
            material.SetInteger(HeightFilterNoiseTypeId, (int)filter.Noise.Type);
            material.SetVector(HeightFilterNoiseParamsId, filter.Noise.Parameters);
        }

        /// <param name="reach">The filter reads the steepest ground within this distance, in metres.</param>
        /// <param name="reachFade">Steep ground counts less with its distance.</param>
        internal static void SetSlopeFilter(Material material, StampRangeFilter filter, bool available, float reach = 0f,
            bool reachFade = false)
        {
            material.SetInteger(UseSlopeFilterId, filter.Enabled && available ? 1 : 0);
            material.SetFloat(SlopeFilterReachId, reach);
            material.SetInteger(SlopeFilterReachFadeId, reachFade ? 1 : 0);
            material.SetVector(SlopeFilterRangeId, filter.Range * Mathf.Deg2Rad);
            material.SetVector(SlopeFilterSmoothnessId, filter.Smoothness * Mathf.Deg2Rad);
            material.SetFloat(SlopeFilterWeightId, filter.Weight);
            material.SetInteger(SlopeFilterNoiseTypeId, (int)filter.Noise.Type);
            material.SetVector(SlopeFilterNoiseParamsId, filter.Noise.Parameters);
        }
    }
}
