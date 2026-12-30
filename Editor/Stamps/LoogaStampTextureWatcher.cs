using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Reports reimported textures to the stamp world updater, so that stamps that sample a rebaked height, falloff or
    /// noise texture update like after a settings change.
    /// </summary>
    internal sealed class LoogaStampTextureWatcher : AssetPostprocessor
    {
        private static void OnPostprocessAllAssets(string[] imported, string[] deleted, string[] moved,
            string[] movedFrom)
        {
            List<Texture> textures = null;
            HashSet<string> sources = null;
            foreach (string path in imported)
            {
                if (!typeof(Texture).IsAssignableFrom(AssetDatabase.GetMainAssetTypeAtPath(path))) continue;
                // A stamp does not keep its texture loaded, so a texture that is not loaded can still have a stamp. A load
                // of every imported texture used much memory on a project-wide import.
                if (!AssetDatabase.IsMainAssetAtPathLoaded(path))
                {
                    sources ??= LoogaStampSourceResidency.SourcePaths();
                    if (!sources.Contains(path)) continue;
                }
                var texture = AssetDatabase.LoadAssetAtPath<Texture>(path);
                if (!texture) continue;
                textures ??= new List<Texture>();
                textures.Add(texture);
            }
            if (textures != null)
            {
                LoogaStampWorldUpdater.MarkTexturesChanged(textures);
            }
        }
    }
}
