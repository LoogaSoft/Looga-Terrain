using System;
using UnityEngine;

namespace LoogaSoft.Terrain.Surface
{
    /// <summary>The settings of <see cref="GroundTint"/>.</summary>
    [Serializable]
    public sealed class GroundTintSettings
    {
        [Tooltip("The world color map and the plant maps. A tool of the project writes them.")]
        public LoogaGroundMaps Maps;
        [Min(0f), Tooltip("Brightness of the color map on the ground.")]
        public float ColorScale = 1f;
        [Min(0f), Tooltip("Brightness of the plant colors that the ground shows far from the camera.")]
        public float PlantColorScale = 1f;
        [Tooltip("Factor on the color map part of the far plant color, in linear RGB. Far ground has no sunlit blades, so " +
                 "it can need another color than the near plants.")]
        public Vector3 FarPlantTint = Vector3.one;
        [Min(0f), Tooltip("Saturation of the color map part of the far plant color. 1 = no change.")]
        public float FarPlantSaturation = 1f;
        [ColorUsage(false), Tooltip("Far plant color of the layers with bare far cover, where the maps have no plants. " +
                 "Match the mean far color of the plant areas.")]
        public Color BareCanopyColor = new(0.05f, 0.08f, 0.03f, 1f);
    }
}
