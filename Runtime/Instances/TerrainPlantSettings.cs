using System;
using LoogaSoft.Instancing;
using UnityEngine;

namespace LoogaSoft.Terrain.Instances
{
    /// <summary>Shadow range and shader support of the plants on a terrain. All terrains of a world share one value.</summary>
    [Serializable]
    public struct TerrainPlantSettings
    {
        [Tooltip("Shadow distance of the plants whose settings have no distance, in meters.")]
        [Min(0)] public float ShadowDistance;
        [Tooltip("Support for plant shaders that need more data, for example SpeedTree. Empty: the plants need no support.")]
        public InstanceMaterialProfile MaterialProfile;

        /// <summary>Values for a new world.</summary>
        public static TerrainPlantSettings Default => new() { ShadowDistance = 1000f };

        /// <summary>Returns the settings with each value in its valid range.</summary>
        public TerrainPlantSettings Normalized()
        {
            TerrainPlantSettings result = this;
            result.ShadowDistance = Mathf.Max(0f, ShadowDistance);
            return result;
        }
    }
}
