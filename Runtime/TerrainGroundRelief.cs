using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Test, off by default: real bumps in the ground near the camera, in place of the parallax. The tiles near the camera draw with
    /// a shader that splits their triangles and lifts the vertices by the texture height of the strongest layer
    /// (LoogaTerrainSurfaceRelief.shader). Physics, plants, and shadow maps keep the flat ground. A player build does not
    /// contain the shader yet.
    /// </summary>
    public static class TerrainGroundRelief
    {
        private const string ShaderName = "Looga/Terrain/Surface (Relief)";
        // The meters past the fade distance where the small lift of the shader ends (LOOGA_RELIEF_LIFT_END).
        private const float Margin = 4f;
        private static readonly int ReliefId = Shader.PropertyToID("_LoogaRelief");
        private static readonly int ReliefShapeId = Shader.PropertyToID("_LoogaReliefShape");
        private static readonly int ReliefSelectId = Shader.PropertyToID("_ReliefSelect");

        private static readonly Dictionary<Material, Material> Materials = new();
        private static readonly List<Material> Destroyed = new();
        private static Shader s_shader;
        private static bool s_wasOn;

        /// <summary>True: the ground near the camera has real bumps.</summary>
        public static bool Enabled { get; set; }

        /// <summary>The height of the bumps in meters, from the lowest to the highest point of the texture height.</summary>
        public static float Height { get; set; } = 0.06f;

        /// <summary>The only layer with bumps, or -1 for all layers. The Parallax Depth of a layer scales its bumps.</summary>
        public static int Layer { get; set; } = -1;

        /// <summary>The camera distance in meters where the bumps start to fade out.</summary>
        public static float FadeStart { get; set; } = 15f;

        /// <summary>The camera distance in meters where the bumps end.</summary>
        public static float FadeEnd { get; set; } = 25f;

        /// <summary>The size of a triangle edge on the screen, in pixels.</summary>
        public static float EdgePixels { get; set; } = 3f;

        /// <summary>The smallest triangle edge in meters.</summary>
        public static float SmallestEdge { get; set; } = 0.005f;

        private static float Reach => Mathf.Max(FadeEnd, FadeStart + 0.01f) + Margin;

        private static bool IsActive => Enabled && Height > 0f && s_shader && s_shader.isSupported;

        // Sets the values of a camera before its terrain selection.
        internal static void Begin(Camera camera)
        {
            if (Enabled && !s_shader)
            {
                s_shader = Shader.Find(ShaderName);
            }
            bool on = IsActive && !camera.orthographic;
            if (!on && !s_wasOn) return;

            s_wasOn = on;
            float end = Mathf.Max(FadeEnd, FadeStart + 0.01f);
            float pixelSize = 2f * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) / Mathf.Max(1, camera.pixelHeight);
            Shader.SetGlobalVector(ReliefId, on ? new Vector4(Height, FadeStart, end, Layer) : Vector4.zero);
            Shader.SetGlobalVector(ReliefShapeId, new Vector4(Mathf.Max(SmallestEdge, 0.002f),
                pixelSize * Mathf.Max(EdgePixels, 1f), 0f, 0f));
        }

        // The patches near the camera use the smallest size, because a triangle splits at most 64 times along an edge.
        internal static void BindSelection(ComputeShader selection, Camera camera)
        {
            selection.SetVector(ReliefSelectId, IsActive && !camera.orthographic
                ? new Vector4(Reach, Height, 0f, 0f) : Vector4.zero);
        }

        // The material that draws a tile: the relief copy of the surface material for a tile near the camera.
        internal static Material MaterialFor(Camera camera, Bounds bounds, Material surface)
        {
            if (!IsActive || camera.orthographic || surface.shader.name != Surface.LoogaTerrainSurface.PatchesShaderName ||
                bounds.SqrDistance(camera.transform.position) > Reach * Reach)
            {
                return surface;
            }
            if (!Materials.TryGetValue(surface, out Material relief) || !relief)
            {
                ReleaseDestroyed();
                relief = new Material(s_shader) { name = surface.name + " (Relief)", hideFlags = HideFlags.HideAndDontSave };
                Materials[surface] = relief;
            }
            relief.CopyPropertiesFromMaterial(surface);
            return relief;
        }

        internal static void Release()
        {
            foreach (Material material in Materials.Values)
            {
                CoreUtils.Destroy(material);
            }
            Materials.Clear();
        }

        private static void ReleaseDestroyed()
        {
            Destroyed.Clear();
            foreach (KeyValuePair<Material, Material> pair in Materials)
            {
                if (!pair.Key) Destroyed.Add(pair.Key);
            }
            foreach (Material surface in Destroyed)
            {
                CoreUtils.Destroy(Materials[surface]);
                Materials.Remove(surface);
            }
        }
    }
}
