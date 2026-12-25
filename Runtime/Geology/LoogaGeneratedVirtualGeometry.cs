using System;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// Draws the generated rock of rock faces, rock formations, cliff walls and block arches as virtual geometry (Looga Graphics Pro
    /// <c>VgScene.Default</c>, drawn by the Looga Virtual Geometry renderer feature). Off by default: the rock then draws
    /// as mesh chunks with levels of detail.
    /// </summary>
    /// <remarks>
    /// With virtual geometry, each rock chunk is one instance with the finest rock mesh. The chunk keeps a collider
    /// (a position-only copy of its level 1 mesh) and, when it has terrain cover, mesh renderers for the cover only. A
    /// chunk with noise cut-aways or at a cave entrance draws with a masked copy of its material. It stays on the mesh
    /// path when its shader has no masked passes. The virtual geometry data is cached next to the mesh cache file of the
    /// generator (a ".vg" file), and a player build ships it when this lever is on in the editor. Set the lever before
    /// the generators load (for example in a <c>RuntimeInitializeOnLoadMethod</c>); a later change makes the generators
    /// load again.
    /// </remarks>
    public static class LoogaGeneratedVirtualGeometry
    {
        // The editor keeps the state over script reloads, so the generators find it when they enable again.
        private const string StateKey = "LoogaSoft.Terrain.GeneratedVirtualGeometry";

        private static bool? s_Enabled;

        /// <summary>True when the generated rock draws as virtual geometry. A change raises <see cref="Changed"/>.</summary>
        public static bool Enabled
        {
            get
            {
#if UNITY_EDITOR
                s_Enabled ??= UnityEditor.SessionState.GetBool(StateKey, false);
#endif
                return s_Enabled ?? false;
            }
            set
            {
                if (Enabled == value) return;

                s_Enabled = value;
#if UNITY_EDITOR
                UnityEditor.SessionState.SetBool(StateKey, value);
#endif
                Changed?.Invoke();
            }
        }

        /// <summary>The lever changed. The generators load or build their rock again.</summary>
        public static event Action Changed;

        /// <summary>The rock chunks that draw as virtual geometry instances now.</summary>
        public static int InstanceCount { get; internal set; }

        /// <summary>The rock chunks that stay on the mesh path while the lever is on (their shader cannot clip).</summary>
        public static int MeshPathChunkCount { get; internal set; }
    }
}
