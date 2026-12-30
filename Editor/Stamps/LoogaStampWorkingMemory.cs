using LoogaSoft.Inspector.Editor;
using UnityEditor;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Releases the GPU working memory of the stamp worlds (<see cref="LoogaStampWorld.ReleaseWorkingMemory"/>) when all
    /// Looga work stays settled. After a stamp edit or a rebuild, the worlds keep height outputs, work textures,
    /// neighbourhood rings and cached distance fields (Kubera World: about 2 GB) so that the next edits are fast.
    /// </summary>
    /// <remarks>
    /// Two steps: after <see cref="WorkIdleSeconds"/> the textures that cost nothing to make again, after
    /// <see cref="CacheIdleSeconds"/> also the caches. Without the caches, the next edit evaluates its neighbour tiles and
    /// builds its distance fields again (Kubera World: a region update of 12 s took 27 s, with a 21 s frame).
    /// The stored maps (<see cref="LoogaStampWorld.ReleaseMaps"/>) go earlier, after <see cref="MapIdleSeconds"/> without
    /// work and without a read of a map: a file has them, and the next edit reads only the maps of its terrains. The
    /// textures of the generated masks (<see cref="StampMask"/>) go at the same time.
    /// </remarks>
    [InitializeOnLoad]
    internal static class LoogaStampWorkingMemory
    {
        /// <summary>Time without Looga work and map reads before the stored maps are only in their files.</summary>
        internal const double MapIdleSeconds = 20.0;

        /// <summary>Time without Looga work before the release of the work textures.</summary>
        internal const double WorkIdleSeconds = 60.0;

        /// <summary>Time without Looga work before the release of the caches.</summary>
        internal const double CacheIdleSeconds = 600.0;

        // Start of the idle time, or a negative value when work runs or both releases are done.
        private static double s_IdleSince = -1.0;
        private static bool s_WorkReleased;
        private static bool s_Busy = true;
        // Start of the time without work and map reads, or a negative value when the maps are released.
        private static double s_MapsIdleSince = -1.0;
        private static int s_MapLoads;
        // True after a release until all maps have their files.
        private static bool s_MapsWriting;

        static LoogaStampWorkingMemory()
        {
            LoogaActivity.LoadSettled += StartIdle;
            LoogaActivity.Changed += OnActivityChanged;
            EditorApplication.update += Update;
        }

        /// <summary>The GPU memory that the last release gave back, in bytes.</summary>
        internal static long LastReleasedBytes { get; private set; }

        /// <summary>
        /// Releases the working memory of all enabled stamp worlds now, with the caches when <paramref name="caches"/>
        /// is true. Returns the bytes released.
        /// </summary>
        internal static long Release(bool caches)
        {
            long bytes = 0;
            foreach (LoogaStampWorld world in LoogaStampWorld.Enabled)
            {
                if (world) bytes += world.ReleaseWorkingMemory(caches);
            }
            LastReleasedBytes = bytes;
            return bytes;
        }

        private static void StartIdle()
        {
            s_IdleSince = EditorApplication.timeSinceStartup;
            s_WorkReleased = false;
            s_MapsIdleSince = s_IdleSince;
        }

        // New work stops the idle time. The end of the work starts it again.
        private static void OnActivityChanged()
        {
            bool busy = LoogaActivity.PendingWork.Count > 0;
            if (busy)
            {
                s_IdleSince = -1.0;
            }
            else if (s_Busy && LoogaActivity.IsLoadSettled)
            {
                StartIdle();
            }
            s_Busy = busy;
        }

        /// <summary>
        /// Releases the maps that have a file. A scene save can write a map that waits for the Temp file of the last release,
        /// and that map has no other release.
        /// </summary>
        internal static void ReleaseWrittenMaps()
        {
            foreach (LoogaStampWorld world in LoogaStampWorld.Enabled)
            {
                if (!world || !world.IsIdle) continue;
                foreach (StampMap map in world.StoredMaps) map.ReleaseTexture();
            }
        }

        // A tool can read maps without Looga work, so each read of a map starts the time again.
        private static void UpdateMaps()
        {
            if (s_MapsWriting && !StampMapWriter.IsBusy)
            {
                s_MapsWriting = false;
                ReleaseWrittenMaps();
            }
            int loads = StampMap.LoadCount + StampMask.LoadCount;
            if (s_MapLoads != loads)
            {
                s_MapLoads = loads;
                s_MapsIdleSince = EditorApplication.timeSinceStartup;
            }
            if (s_MapsIdleSince < 0.0 || EditorApplication.timeSinceStartup - s_MapsIdleSince < MapIdleSeconds ||
                EditorApplication.isPlayingOrWillChangePlaymode || !LoogaActivity.IsLoadSettled ||
                LoogaActivity.PendingWork.Count > 0) return;

            s_MapsIdleSince = -1.0;
            foreach (LoogaStampWorld world in LoogaStampWorld.Enabled)
            {
                if (!world) continue;
                world.ReleaseMaps();
                // An open update without Looga work: try again later.
                if (!world.IsIdle) s_MapsIdleSince = EditorApplication.timeSinceStartup;
            }
            if (s_MapsIdleSince < 0.0) StampMask.ReleaseTextures();
            s_MapsWriting = StampMapWriter.IsBusy;
        }

        private static void Update()
        {
            UpdateMaps();
            if (s_IdleSince < 0.0) return;
            if (EditorApplication.isPlayingOrWillChangePlaymode || LoogaActivity.PendingWork.Count > 0)
            {
                s_IdleSince = -1.0;
                return;
            }
            double idle = EditorApplication.timeSinceStartup - s_IdleSince;
            if (!s_WorkReleased && idle >= WorkIdleSeconds)
            {
                s_WorkReleased = true;
                Release(false);
            }
            else if (idle >= CacheIdleSeconds)
            {
                s_IdleSince = -1.0;
                Release(true);
            }
        }
    }
}
