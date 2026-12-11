using System.Collections.Generic;
using LoogaSoft.Inspector.Editor;
using LoogaSoft.Terrain.Geology;
using LoogaSoft.Terrain.Instances;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>
    /// Shows terrain work as the "Looga Terrain" task in the editor progress bar: rock face builds, terrain tiles that
    /// initialize or draw natively, live rock parts (<see cref="LiveWork"/>), and vegetation that loads or fell back to
    /// native foliage. All but the tiles drawn natively are pending work for <see cref="LoogaActivity.LoadSettled"/>. Native foliage counts because the usual
    /// reason is cells that still load.
    /// </summary>
    [InitializeOnLoad]
    internal static class LoogaTerrainActivity
    {
        private static readonly List<UnityEngine.Terrain> _terrains = new();

        static LoogaTerrainActivity()
        {
            LoogaActivity.RegisterWork("Looga Terrain", AddEntries);
        }

        // Returns true while work waits or runs.
        private static bool AddEntries(List<string> entries)
        {
            int rockFaces = LoogaRockFace.PendingCount;
            if (rockFaces > 0)
            {
                entries.Add("Rock faces: building " + rockFaces);
            }

            bool live = false;
            foreach (string name in LiveWork.Names)
            {
                int count = LiveWork.CountPending(name);
                if (count == 0) continue;
                live = true;
                entries.Add(name + ": " + count + " wait or run");
            }

            UnityEngine.Terrain.GetActiveTerrains(_terrains);
            int initializing = 0;
            int native = 0;
            string nativeReason = null;
            int loading = 0;
            int nativeFoliage = 0;
            int foliageWaiting = 0;
            string foliageReason = null;
            foreach (UnityEngine.Terrain terrain in _terrains)
            {
                if (!terrain) continue;
                if (terrain.TryGetComponent(out TerrainRenderer renderer) && renderer.isActiveAndEnabled &&
                    !renderer.IsReady)
                {
                    if (string.IsNullOrEmpty(renderer.Diagnostic))
                    {
                        initializing++;
                    }
                    else
                    {
                        native++;
                        nativeReason ??= renderer.Diagnostic;
                    }
                }
                if (!terrain.TryGetComponent(out TerrainVegetationProvider provider) ||
                    !provider.isActiveAndEnabled) continue;
                // Without the editor preview, native foliage in edit mode is the expected state.
                bool expectsLooga = Application.isPlaying || provider.EditorPreviewActive;
                if (!expectsLooga) continue;
                if (terrain.drawTreesAndFoliage && !provider.IsRendering)
                {
                    nativeFoliage++;
                    foliageReason ??= provider.Diagnostic;
                    // A fallback with a reason and nothing to wait for (for example a shader with errors) stays until
                    // its cause is fixed. It is a state, not work: as work, it would keep the editor from settling.
                    if (string.IsNullOrEmpty(provider.Diagnostic) || provider.SourceStatus.IsWaiting)
                    {
                        foliageWaiting++;
                    }
                }
                // After a script reload, native foliage stays hidden while the vegetation loads.
                else if (!provider.IsRendering || provider.LastMissingRequiredCells > 0)
                {
                    loading++;
                }
            }
            if (initializing > 0)
            {
                entries.Add("Terrain: initializing " + initializing + " tiles");
            }
            if (native > 0)
            {
                entries.Add("Terrain: " + native + " tiles drawn natively (" + nativeReason + ")");
            }
            if (loading > 0)
            {
                entries.Add("Vegetation: loading cells on " + loading + " terrains");
            }
            if (nativeFoliage > 0)
            {
                entries.Add("Vegetation: " + nativeFoliage + " terrains on native foliage, slow" +
                    (string.IsNullOrEmpty(foliageReason) ? "" : " (" + foliageReason + ")"));
            }
            return live || rockFaces > 0 || initializing > 0 || loading > 0 || foliageWaiting > 0;
        }
    }
}
