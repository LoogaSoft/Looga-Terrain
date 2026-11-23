using System.Collections.Generic;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Shows the stamp world updates as the "Looga Stamps" task in the editor progress bar. A world that is not settled
    /// (see <see cref="LoogaStampWorldUpdater.IsSettled"/>), for example while it waits for texture sources after a
    /// load, is pending work for <see cref="LoogaActivity.LoadSettled"/>.
    /// </summary>
    [InitializeOnLoad]
    internal static class LoogaStampActivity
    {
        static LoogaStampActivity()
        {
            LoogaActivity.RegisterWork("Looga Stamps", AddEntries);
        }

        // Returns true while a world has work that waits or runs. The updater does not run in play mode.
        private static bool AddEntries(List<string> entries)
        {
            bool pending = false;
            foreach (LoogaStampWorld world in LoogaStampWorld.Enabled)
            {
                if (!world || !world.UpdateInEditor) continue;
                pending |= !EditorApplication.isPlayingOrWillChangePlaymode && !LoogaStampWorldUpdater.IsSettled(world);
                string prefix = LoogaStampWorld.Enabled.Count > 1 ? "Stamps (" + world.name + "): " : "Stamps: ";
                if (world.HasRequestedUpdate)
                {
                    entries.Add(prefix + "update requested");
                }
                if (world.PlacementsPending)
                {
                    Vector2Int progress = world.PlacementProgress;
                    entries.Add(progress.x < progress.y
                        ? prefix + "placing objects and details, terrain " + progress.x + " of " + progress.y
                        : prefix + "reading back placements");
                }
                else if (world.IsUpdating)
                {
                    entries.Add(prefix + (world.HeightChecksPending ? "writing heights and textures" : "updating"));
                }
                else if (world.HeightChecksPending)
                {
                    entries.Add(prefix + "checking height writes");
                }
                int unsynchronized = world.UnsynchronizedHeightCount;
                if (unsynchronized > 0 && !world.IsUpdating)
                {
                    entries.Add(prefix + "synchronizing CPU heights, " + unsynchronized + " terrains left");
                }
            }
            return pending;
        }
    }
}
