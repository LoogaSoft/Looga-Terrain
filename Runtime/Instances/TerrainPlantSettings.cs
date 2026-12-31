using System;
using LoogaSoft.Instancing;
using UnityEngine;

namespace LoogaSoft.Terrain.Instances
{
    /// <summary>Loading limits and shadow range of the plants on a terrain. All terrains of a world share one value.</summary>
    [Serializable]
    public struct TerrainPlantSettings
    {
        [Tooltip("Maximum shadow distance before the settings of a plant apply, in meters.")]
        [Min(0)] public float ShadowDistance;
        [Range(0, 7)] public int MinimumShadowLod;
        [Tooltip("Load only the plants near the cameras. Off: all plants stay loaded.")]
        public bool Streaming;
        [Tooltip("Extra distance in which plants load before a camera needs them, in meters.")]
        [Min(0)] public float PrefetchMargin;
        [Min(1)] public int CellsPerUpdate;
        [Min(1)] public int ResidentCellLimit;
        [Tooltip("Largest number of loaded plants for each terrain. A larger population keeps native rendering.")]
        [Min(1)] public int InstanceLimit;
        public VegetationStreamingBudget Budget;
        public InstanceVisibilityMode VisibilityMode;
        public InstanceMaterialProfile MaterialProfile;
        [Tooltip("Make detail placements from the terrain data instead of the native placements.")]
        public bool GeneratedDetails;
        public DetailGenerationBackend DetailBackend;
        [Min(1)] public int GeneratedDetailLimit;

        /// <summary>Values for a new world.</summary>
        public static TerrainPlantSettings Default => new()
        {
            ShadowDistance = 1000f,
            Streaming = true,
            PrefetchMargin = 32f,
            CellsPerUpdate = 4,
            ResidentCellLimit = 256,
            InstanceLimit = 250000,
            Budget = VegetationStreamingBudget.Default,
            DetailBackend = DetailGenerationBackend.Compute,
            GeneratedDetailLimit = 262144
        };

        /// <summary>Returns the settings with each value in its valid range.</summary>
        public TerrainPlantSettings Normalized()
        {
            TerrainPlantSettings result = this;
            result.ShadowDistance = Mathf.Max(0f, ShadowDistance);
            result.MinimumShadowLod = Mathf.Clamp(MinimumShadowLod, 0, 7);
            result.PrefetchMargin = Mathf.Max(0f, PrefetchMargin);
            result.CellsPerUpdate = Mathf.Max(1, CellsPerUpdate);
            result.ResidentCellLimit = Mathf.Max(1, ResidentCellLimit);
            result.InstanceLimit = Mathf.Max(1, InstanceLimit);
            result.GeneratedDetailLimit = Mathf.Max(1, GeneratedDetailLimit);
            result.Budget = Budget.Normalized();
            return result;
        }
    }
}
