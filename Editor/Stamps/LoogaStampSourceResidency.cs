using System.Collections.Generic;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Keeps the source textures of the stamps in memory only while the stamps evaluate. A scene keeps every texture
    /// that its stamps reference loaded, on the CPU and the GPU, although the stamps read them only when they evaluate.
    /// When all Looga work settles (<see cref="LoogaActivity"/>: the load settles, or the pending work ends), this
    /// unloads the height, falloff and weight noise textures of the stamps of the enabled stamp worlds. The next read of
    /// such a texture (a property, a GPU bind) loads it again from disk, so an evaluation gets its sources back; the next
    /// settle unloads them again. Textures that a loaded material uses stay: they draw every frame.
    /// </summary>
    [InitializeOnLoad]
    internal static class LoogaStampSourceResidency
    {
        // Asset paths of the textures that this class unloaded. LoogaStampTextureWatcher reports their reimports too.
        private static readonly HashSet<string> s_ReleasedPaths = new();
        private static bool s_Busy = true;

        static LoogaStampSourceResidency()
        {
            LoogaActivity.LoadSettled += () => Release();
            LoogaActivity.Changed += OnActivityChanged;
        }

        /// <summary>The textures that the last release unloaded.</summary>
        internal static int LastReleasedCount { get; private set; }

        /// <summary>True when this class unloaded the texture at the asset path.</summary>
        internal static bool IsReleased(string path)
        {
            return s_ReleasedPaths.Contains(path);
        }

        // Work that ends after the load (a stamp edit, a rebuild) leaves its sources loaded: release them once it ends.
        private static void OnActivityChanged()
        {
            bool busy = LoogaActivity.PendingWork.Count > 0;
            if (s_Busy && !busy && LoogaActivity.IsLoadSettled) Release();
            s_Busy = busy;
        }

        /// <summary>Unloads the stamp source textures. Returns the number of textures that it unloaded.</summary>
        internal static int Release()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return 0;

            var sources = new HashSet<Texture>();
            var components = new List<Component>();
            foreach (LoogaStampWorld world in LoogaStampWorld.Enabled)
            {
                if (!world) continue;
                world.GetComponentsInChildren(true, components);
                foreach (Component component in components) AddSources(component, sources);
            }
            if (sources.Count == 0) return 0;

            HashSet<Texture> drawn = MaterialTextures();
            // The checks use instance ids only: a property read or a native call on a released texture loads it again.
            var loaded = new HashSet<EntityId>();
            foreach (Texture texture in Resources.FindObjectsOfTypeAll<Texture>()) loaded.Add(texture.GetEntityId());
            int released = 0;
            foreach (Texture texture in sources)
            {
                EntityId id = texture.GetEntityId();
                if (!loaded.Contains(id) || drawn.Contains(texture)) continue;

                // Only textures from asset files reload on their next read.
                string path = AssetDatabase.GetAssetPath(id);
                if (string.IsNullOrEmpty(path)) continue;

                s_ReleasedPaths.Add(path);
                Resources.UnloadAsset(texture);
                released++;
            }
            LastReleasedCount = released;
            return released;
        }

        private static void AddSources(Component component, HashSet<Texture> sources)
        {
            switch (component)
            {
                case LoogaHeightStamp height:
                    Add(sources, height.Texture);
                    Add(sources, height.Falloff);
                    break;
                case LoogaTextureStamp texture:
                    Add(sources, texture.Falloff);
                    break;
                case LoogaClearStamp clear:
                    Add(sources, clear.Falloff);
                    Add(sources, clear.WeightNoise);
                    Add(sources, clear.Weight2Noise);
                    break;
                case LoogaObjectStamp objects:
                    Add(sources, objects.Falloff);
                    Add(sources, objects.WeightNoise);
                    Add(sources, objects.Weight2Noise);
                    break;
                case LoogaDetailStamp details:
                    Add(sources, details.Falloff);
                    Add(sources, details.WeightNoise);
                    Add(sources, details.Weight2Noise);
                    break;
            }
        }

        private static void Add(HashSet<Texture> sources, Texture texture)
        {
            if (texture) sources.Add(texture);
        }

        private static void Add(HashSet<Texture> sources, StampFalloff falloff)
        {
            if (falloff != null) Add(sources, falloff.Texture);
        }

        private static void Add(HashSet<Texture> sources, StampWeightNoise noise)
        {
            if (noise != null) Add(sources, noise.Texture);
        }

        // The textures of the loaded materials.
        private static HashSet<Texture> MaterialTextures()
        {
            var textures = new HashSet<Texture>();
            foreach (Material material in Resources.FindObjectsOfTypeAll<Material>())
            {
                if (!material) continue;

                foreach (int id in material.GetTexturePropertyNameIDs())
                {
                    Texture texture = material.GetTexture(id);
                    if (texture) textures.Add(texture);
                }
            }
            return textures;
        }
    }
}
