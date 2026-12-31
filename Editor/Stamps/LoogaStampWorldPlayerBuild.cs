using System.Collections.Generic;
using LoogaSoft.Terrain.Surface;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Saves the current stamp result into the terrain data before a player build. A player reads the saved heights,
    /// alphamaps and placements of the terrain data.
    /// </summary>
    /// <remarks>
    /// The stamp world writes the heights and the alphamaps on the GPU. It copies them to the CPU when the scene saves.
    /// An asset save without a scene save, for example the save at the start of a build or a save of a scene that has
    /// no changes, writes the old CPU copies. After an editor start the CPU copies hold the saved files, so such a save
    /// can keep an old result for any number of builds (Kubera World 2026-11-15: rock and scree patches of the live
    /// cliffs were missing in the player). This step stops the build while a stamp world updates, or while an area shows
    /// stamps without the textures of their sources. It saves nothing in that case. Otherwise it waits for the
    /// placements, copies the heights and the alphamaps to the CPU and saves the terrain data of each world.
    /// </remarks>
    internal sealed class LoogaStampWorldPlayerBuild : IPreprocessBuildWithReport
    {
        // Before the generated mesh step (-100), whose generators read the heights.
        public int callbackOrder => -200;

        public void OnPreprocessBuild(BuildReport report)
        {
            LoogaStampWorld[] worlds = LoogaSoft.Instancing.UnityObjects.FindAll<LoogaStampWorld>();
            var problems = new List<string>();
            foreach (LoogaStampWorld world in worlds)
            {
                if (world.HasMissedSources)
                {
                    string stamp = world.MissedSourceName;
                    problems.Add(world.name + (stamp == null
                        ? " must write an area again whose stamps had no source texture"
                        : " has ground without the source texture of the stamp " + stamp));
                }
                else if (world.IsUpdating || world.HasRequestedUpdate)
                {
                    problems.Add(world.name + " still updates");
                }
            }
            if (problems.Count > 0)
            {
                throw new BuildFailedException("[Looga Terrain] The ground is not complete: " +
                    string.Join(", ", problems) + ". Start the build again when the stamp worlds are idle.");
            }

            int saved = 0;
            foreach (LoogaStampWorld world in worlds)
            {
                world.WaitForPendingPlacements();
                world.WaitForPendingHeights();
                world.SynchronizeHeights();
                world.SynchronizeTextures();
            }
            // The files import in one refresh at the end, not one refresh for each file.
            AssetDatabase.StartAssetEditing();
            try
            {
                foreach (LoogaStampWorld world in worlds)
                {
                    foreach (UnityEngine.Terrain terrain in world.Terrains)
                    {
                        if (!terrain) continue;
                        // Packed storage: the asset of the texture layers ships, so it must hold the last write.
                        if (LoogaTerrainTile.TryGet(terrain, out LoogaTerrainSurfaceBinding binding) && binding.ControlMaps &&
                            EditorUtility.IsDirty(binding.ControlMaps))
                        {
                            AssetDatabase.SaveAssetIfDirty(binding.ControlMaps);
                            saved++;
                        }
                        if (!terrain.terrainData || !EditorUtility.IsDirty(terrain.terrainData)) continue;

                        AssetDatabase.SaveAssetIfDirty(terrain.terrainData);
                        saved++;
                    }
                }
            }
            finally
            {
                AssetDatabase.StopAssetEditing();
            }
            if (saved > 0)
            {
                Debug.Log("[Looga Terrain] Saved the stamp result of " + saved + " terrains for the player build.");
            }
        }
    }
}
