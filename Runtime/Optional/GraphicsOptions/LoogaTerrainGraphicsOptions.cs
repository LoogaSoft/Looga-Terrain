using LoogaSoft.GraphicsOptions;
using LoogaSoft.Terrain.Instances;
using LoogaSoft.Terrain.Water;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>Registers the graphics options of Looga Terrain.</summary>
    internal static class LoogaTerrainGraphicsOptions
    {
        private static readonly float[] DensityScales = { 0.25f, 0.5f, 0.75f, 1f };
        // The ends of r.ViewDistanceScale of Unreal.
        private static readonly float[] ViewDistanceScales = { 0.4f, 1f };

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register()
        {
            // Only for tuning and comparisons.
            LoogaGraphicsOptions.MarkDeveloperSettings("LoogaOceanWaves.PauseWhenHidden", "LoogaWaterReflectionFeature.MergeDepthDraws",
                "LoogaWaterReflectionFeature.SkipHiddenWater", "TerrainDisplacement.EdgePixels",
                "TerrainDisplacement.SmallestEdge", "TerrainGroundShading.TileDistance",
                "TerrainRenderer.OcclusionCulling", "TerrainRenderer.ShadowBindingReuse", "TerrainVirtualTexture.ShadeDirectly");
            LoogaGraphicsOptions.Register(new LoogaGraphicsOption("looga.small-plant-density", LoogaQualityGroup.Foliage,
                "Grass And Small Plants",
                "The share of the grass, flowers and small plants that draws. Trees and bushes do not change.",
                new[] { "25%", "50%", "75%", "100%" }, new[] { 0, 1, 2, 3 }, SetDensity).ForPlayers());
            LoogaGraphicsOptions.Register(new LoogaGraphicsOption("looga.water-reflections", LoogaQualityGroup.Reflections,
                "Water Reflections",
                "What the water reflects.\nSky: the sky and the reflection probes.\nScreen: also the trees, rocks and buildings on the " +
                "screen.\nScreen And Rays: also what the screen does not show. It needs ray tracing hardware and the global illumination.",
                new[] { "Sky", "Screen", "Screen And Rays" }, new[] { 0, 2 }, SetWaterReflections)
                .ForPlayers().WithProjectLevel(FindWaterReflections));
            LoogaGraphicsOptions.Register(new LoogaGraphicsOption("looga.ocean-waves", LoogaQualityGroup.Effects, "Ocean Waves",
                "How finely the waves of the sea are calculated. The large waves are the same for all players.\n" +
                "Low: 256 points along each side of a wave tile, without the smallest ripples.\nMedium: 512.\nHigh: 1024 (much slower).",
                new[] { "Low", "Medium", "High" }, new[] { 0, 1 }, SetOceanWaves).ForPlayers().WithProjectLevel(FindOceanWaves));
            LoogaGraphicsOptions.Register(new LoogaGraphicsOption("looga.small-object-distance", LoogaDeveloperTopics.PlantsAndRocks,
                "Small Object Distance",
                "How far away grass, small plants and small objects draw. Trees, rocks and other objects without a view distance do " +
                "not change. Not a player setting: virtual geometry draws far plants almost for free.",
                new[] { "40%", "100%" },
                level => VegetationSettings.ViewDistanceScale = level >= 0 ? ViewDistanceScales[level] : 1f));
            LoogaGraphicsOptions.Register(new LoogaGraphicsOption("looga.stored-close-ground", LoogaDeveloperTopics.Ground, "Stored Close Ground",
                "How the ground near the camera gets its color and shape.\nOff (default): calculate each pixel in each frame.\n" +
                "On: calculate each patch once and store it (faster, about 100 MB more GPU memory at 4K; no parallax yet).",
                new[] { "Off", "On" }, level => TerrainVirtualTexture.CloseDetail = level > 0).WithProjectLevel(0));
            LoogaGraphicsOptions.Register(new LoogaGraphicsOption("looga.shared-ground-shading", LoogaDeveloperTopics.Ground,
                "Shared Ground Shading",
                "How the ground near the camera is calculated.\nOff: each pixel alone, in the draw.\n" +
                "Each Pixel: each pixel alone, in compute (faster, the same picture).\n" +
                "Shared (default): pixels that look alike share one calculation, as the plants do (fastest, the ground is a little softer).",
                new[] { "Off", "Each Pixel", "Shared" }, SetGroundShading));
            LoogaGraphicsOptions.Register(new LoogaGraphicsOption("looga.ground-bumps", LoogaQualityGroup.Terrain, "Ground Bumps",
                "How the stones and holes of the ground near the camera look.\nOff: flat.\n" +
                "Parallax: an effect that looks deep, on a flat ground.\nDisplacement: real shapes.\n" +
                "The terrain surface decides which of them it uses.",
                new[] { "Off", "Parallax", "Displacement" }, new[] { 0, 2 },
                level => TerrainDisplacement.Highest = level < 0 ? GroundBumps.Displacement : (GroundBumps)level)
                .ForPlayers().WithProjectLevel(2));
        }

        private static void SetWaterReflections(int level)
        {
            LoogaWaterReflectionFeature.ScreenSpaceReflectionsOverride = level < 0 ? null : level > 0;
            LoogaWaterReflectionFeature.HardwareRays = level != 1;
        }

        private static int FindWaterReflections()
        {
            LoogaWaterReflectionFeature feature = LoogaGraphicsOptions.FindRendererFeature<LoogaWaterReflectionFeature>();
            return feature != null && feature.ScreenSpaceReflections ? 2 : 0;
        }

        private static int FindOceanWaves()
        {
            var ocean = Object.FindAnyObjectByType<LoogaOceanWaves>();
            return ocean == null ? 1 : ocean.OwnResolution switch
            {
                LoogaOceanWaves.Resolution.Texels256 => 0,
                LoogaOceanWaves.Resolution.Texels512 => 1,
                _ => 2
            };
        }

        private static void SetOceanWaves(int level)
        {
            LoogaOceanWaves.ResolutionOverride = level switch
            {
                < 0 => null,
                0 => LoogaOceanWaves.Resolution.Texels256,
                1 => LoogaOceanWaves.Resolution.Texels512,
                _ => LoogaOceanWaves.Resolution.Texels1024
            };
        }

        private static void SetGroundShading(int level)
        {
            // The project level (no choice) is the default.
            TerrainGroundShading.Enabled = level != 0;
            TerrainGroundShading.PixelsPerShade = level == 1 ? 1 : 4;
        }

        private static void SetDensity(int level)
        {
            VegetationSettings.DetailDensityScale = level >= 0 ? DensityScales[level] : 1f;
        }
    }
}
