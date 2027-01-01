using LoogaSoft.Lighting;
using LoogaSoft.SunRays;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>How the ground near the camera shows the heights of its textures. Each value includes the ones before it.</summary>
    public enum GroundBumps
    {
        /// <summary>The ground is flat.</summary>
        Off,
        /// <summary>Parallax occlusion mapping where the surface uses it.</summary>
        Parallax,
        /// <summary>Displacement where the surface uses it, and parallax where the displacement ends.</summary>
        Displacement
    }

    /// <summary>
    /// Displacement of the ground near the camera: the texture heights move the terrain surface, in place of the parallax. The
    /// tiles near the camera draw with a shader that splits their triangles (LoogaTerrainSurfaceDisplacement.shader). The
    /// terrain surface has the settings (LoogaTerrainSurface.Displacement). Physics, plants and objects use the terrain
    /// heights, which are the average of the bumps.
    /// </summary>
    public static class TerrainDisplacement
    {
        // The patches next to the displaced ground also have the smallest size.
        private const float Margin = 1f;
        private static readonly int DisplacementId = Shader.PropertyToID("_LoogaDisplacement");
        private static readonly int ViewId = Shader.PropertyToID("_LoogaDisplacementView");
        private static readonly int SelectId = Shader.PropertyToID("_DisplacementSelect");
        private static readonly int ParallaxOffId = Shader.PropertyToID("_LoogaParallaxOff");

        private static GroundBumps s_highest = GroundBumps.Displacement;

        /// <summary>The most that the player's quality allows. The surfaces decide what they use.</summary>
        public static GroundBumps Highest
        {
            get => s_highest;
            set
            {
                s_highest = value;
                Shader.SetGlobalFloat(ParallaxOffId, value == GroundBumps.Off ? 1f : 0f);
            }
        }

        /// <summary>The size of a triangle edge on the screen, in pixels.</summary>
        public static float EdgePixels { get; set; } = 5f;

        /// <summary>The smallest triangle edge in meters.</summary>
        public static float SmallestEdge { get; set; } = 0.005f;

        // The displacement of a surface material: x height, y fade start, z fade end, w the largest height of a layer.
        internal static Vector4 Read(Material surface)
        {
            return surface.HasVector(DisplacementId) ? surface.GetVector(DisplacementId) : Vector4.zero;
        }

        // Sets the values of a camera before its terrain selection.
        internal static void Begin(Camera camera)
        {
            bool on = IsOn(camera);
            float pixelSize = 2f * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, camera.pixelHeight);
            // The sun rays follow the bumps on the screen. Shadow maps do not see them.
            bool shadesItself = !LoogaSunRays.IsActive;
            Shader.SetGlobalVector(ViewId, on
                ? new Vector4(1f, Mathf.Max(SmallestEdge, 0.002f), pixelSize * Mathf.Max(EdgePixels, 1f), shadesItself ? 1f : 0f)
                : Vector4.zero);
        }

        internal static void BindSelection(ComputeShader selection, Camera camera, float reach, float height)
        {
            selection.SetVector(SelectId, IsOn(camera) && height > 0f ? new Vector4(reach + Margin, height, 0f, 0f) : Vector4.zero);
        }

        // True when the camera can see the displacement of a tile.
        internal static bool IsNear(Camera camera, Bounds bounds, Vector4 displacement)
        {
            float reach = displacement.z + Margin;
            return displacement.x > 0f && IsOn(camera) && bounds.SqrDistance(camera.transform.position) < reach * reach;
        }

        // The shadows and the rays use the terrain heights. Displaced ground goes below them and would be in their shadow, so
        // that ground lies lower by the largest height. Returns true when it moved.
        internal static bool LowerShadowGround(float height)
        {
            float lowering = s_highest == GroundBumps.Displacement ? height : 0f;
            if (Mathf.Approximately(lowering, LoogaShadowGround.Lowering)) return false;

            LoogaShadowGround.SetLowering(lowering);
            return true;
        }

        private static bool IsOn(Camera camera)
        {
            return s_highest == GroundBumps.Displacement && !camera.orthographic &&
                camera.cameraType is CameraType.Game or CameraType.SceneView;
        }
    }
}
