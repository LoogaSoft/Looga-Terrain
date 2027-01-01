using System.Collections.Generic;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Keeps the source textures of the stamps in memory only while the stamps evaluate. The first read loads a texture on
    /// the CPU and the GPU (<see cref="StampTexture"/>), and it would stay, although the stamps read it only when they
    /// evaluate. When all Looga work settles (<see cref="LoogaActivity"/>: the load settles, or the pending work ends), this
    /// unloads the height, falloff and weight noise textures of the stamps of the enabled stamp worlds. The next read of
    /// such a texture (a property, a GPU bind) loads it again from disk, so an evaluation gets its sources back; the next
    /// settle unloads them again. Textures that a loaded material uses stay: they draw every frame.
    /// </summary>
    [InitializeOnLoad]
    internal static class LoogaStampSourceResidency
    {
        private static bool s_Busy = true;

        static LoogaStampSourceResidency()
        {
            LoogaActivity.LoadSettled += () => Release();
            LoogaActivity.Changed += OnActivityChanged;
        }

        /// <summary>The textures that the last release unloaded.</summary>
        internal static int LastReleasedCount { get; private set; }

        // Work that ends after the load (a stamp edit, a rebuild) leaves its sources loaded: release them once it ends.
        private static void OnActivityChanged()
        {
            bool busy = LoogaActivity.PendingWork.Count > 0;
            if (s_Busy && !busy && LoogaActivity.IsLoadSettled) Release();
            s_Busy = busy;
        }

        /// <summary>
        /// The asset paths of the textures that the stamps of the enabled stamp worlds use. It loads no texture.
        /// </summary>
        internal static HashSet<string> SourcePaths()
        {
            var paths = new HashSet<string>();
            foreach (EntityId id in SourceIds())
            {
                string path = AssetDatabase.GetAssetPath(id);
                if (!string.IsNullOrEmpty(path)) paths.Add(path);
            }
            return paths;
        }

        /// <summary>Unloads the stamp source textures. Returns the number of textures that it unloaded.</summary>
        internal static int Release()
        {
            if (EditorApplication.isPlayingOrWillChangePlaymode) return 0;

            HashSet<EntityId> sources = SourceIds();
            if (sources.Count == 0) return 0;

            HashSet<Texture> drawn = MaterialTextures();
            int released = 0;
            foreach (Texture texture in Resources.FindObjectsOfTypeAll<Texture>())
            {
                EntityId id = texture.GetEntityId();
                if (!sources.Contains(id) || drawn.Contains(texture)) continue;

                // Only textures from asset files reload on their next read.
                if (string.IsNullOrEmpty(AssetDatabase.GetAssetPath(id))) continue;

                Resources.UnloadAsset(texture);
                released++;
            }
            LastReleasedCount = released;
            return released;
        }

        // The IDs of the source textures. A read of the texture of a stamp would load it, and a check that the texture exists
        // would open its file (0.6 s in Kubera World). Thus the IDs can contain the empty ID and the IDs of missing textures.
        private static HashSet<EntityId> SourceIds()
        {
            var sources = new HashSet<EntityId>();
            var components = new List<Component>();
            foreach (LoogaStampWorld world in LoogaStampWorld.Enabled)
            {
                if (!world) continue;
                world.GetComponentsInChildren(true, components);
                foreach (Component component in components) AddSources(component, sources);
            }
            return sources;
        }

        private static void AddSources(Component component, HashSet<EntityId> sources)
        {
            switch (component)
            {
                case LoogaHeightStamp height:
                    sources.Add(height.TextureId);
                    Add(sources, height.Falloff);
                    break;
                case LoogaStampPlace place:
                    sources.Add(place.HeightTextureId);
                    sources.Add(place.FalloffTextureId);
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

        private static void Add(HashSet<EntityId> sources, StampFalloff falloff)
        {
            if (falloff != null) sources.Add(falloff.TextureId);
        }

        private static void Add(HashSet<EntityId> sources, StampWeightNoise noise)
        {
            if (noise != null) sources.Add(noise.TextureId);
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
