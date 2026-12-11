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
    /// </remarks>
    [InitializeOnLoad]
    internal static class LoogaStampWorkingMemory
    {
        /// <summary>Time without Looga work before the release of the work textures.</summary>
        internal const double WorkIdleSeconds = 60.0;

        /// <summary>Time without Looga work before the release of the caches.</summary>
        internal const double CacheIdleSeconds = 600.0;

        // Start of the idle time, or a negative value when work runs or both releases are done.
        private static double s_IdleSince = -1.0;
        private static bool s_WorkReleased;
        private static bool s_Busy = true;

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

        private static void Update()
        {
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
