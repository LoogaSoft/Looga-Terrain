using System;
using System.Collections.Generic;
using LoogaSoft.Terrain.Surface;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Keeps terrain data and control maps out of asset saves while their stamp world has ground without the textures of its
    /// stamp sources. The assets stay changed in memory. The next save after the world wrote the area again includes them.
    /// </summary>
    internal sealed class LoogaStampIncompleteSaves : AssetModificationProcessor
    {
        private static string[] OnWillSaveAssets(string[] paths)
        {
            HashSet<string> incomplete = null;
            string worlds = null;
            foreach (LoogaStampWorld world in LoogaStampWorld.EnabledWorlds)
            {
                if (!world || !world.HasMissedSources) continue;
                incomplete ??= new HashSet<string>();
                worlds = worlds == null ? world.name : worlds + ", " + world.name;
                AddTerrainAssets(world, incomplete);
            }
            if (incomplete == null) return paths;

            string[] kept = Filter(paths, incomplete);
            if (kept.Length < paths.Length)
            {
                Debug.LogWarning("[Looga Terrain] " + (paths.Length - kept.Length) + " terrain assets of " + worlds +
                    " are not saved: stamps have no texture from their source yet. Save again when the stamp world is idle.");
            }
            return kept;
        }

        /// <summary>The paths without the incomplete ones, in the same order.</summary>
        internal static string[] Filter(string[] paths, HashSet<string> incomplete)
        {
            return Array.FindAll(paths, path => !incomplete.Contains(path));
        }

        private static void AddTerrainAssets(LoogaStampWorld world, HashSet<string> paths)
        {
            foreach (UnityEngine.Terrain terrain in world.Terrains)
            {
                if (!terrain) continue;
                if (terrain.terrainData) paths.Add(AssetDatabase.GetAssetPath(terrain.terrainData));
                if (LoogaTerrainTile.TryGet(terrain, out LoogaTerrainSurfaceBinding binding) && binding.ControlMaps)
                {
                    paths.Add(AssetDatabase.GetAssetPath(binding.ControlMaps));
                }
            }
        }
    }
}
