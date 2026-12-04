using System;
using UnityEngine;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// The terrain heights without the ground that rises around rocks. Generated rock reads them, so a rock does not stand
    /// on the ground that it raises.
    /// </summary>
    internal static class TerrainBaseHeights
    {
        /// <summary>
        /// Gives the heights of a terrain without the raised ground, in the size and the format of its heightmap, or null
        /// when the heightmap has no raised ground. The texture stays valid until the heights change.
        /// </summary>
        internal static Func<UnityEngine.Terrain, RenderTexture> Source;

        /// <summary>
        /// False while the heights are incomplete, for example while stamps wait for their textures after a scene load.
        /// </summary>
        internal static Func<bool> Settled;

        internal static bool AreSettled => Settled == null || Settled();

        /// <summary>
        /// True when the editor load took the heights of a saved result whose scene file, terrain files and stamp code are
        /// the same as at the save, and no heights were written after the load. The heights are then the saved heights.
        /// </summary>
        internal static Func<bool> MatchesSave;

        internal static bool HeightsMatchSave => MatchesSave != null && MatchesSave();

#if UNITY_EDITOR
        private const double RecheckInterval = 0.1;
        private static double _nextCheck;

        /// <summary>
        /// <see cref="AreSettled"/> for checks in each editor update. A negative answer stays for a short time, because
        /// the check reads all stamps.
        /// </summary>
        internal static bool CheckSettled()
        {
            double now = UnityEditor.EditorApplication.timeSinceStartup;
            if (now < _nextCheck) return false;
            if (AreSettled) return true;

            _nextCheck = now + RecheckInterval;
            return false;
        }

        /// <summary>
        /// Waits for complete heights after a component is enabled. The stamp world can be enabled later in the same
        /// load, and it starts its load update some editor updates later, so one positive answer is not sufficient.
        /// </summary>
        internal struct LoadWait
        {
            private const int Updates = 10;
            private const double Seconds = 1.0;
            private int _updates;
            private double _start;

            /// <summary>True when the heights were complete for some time. It stays true.</summary>
            public bool Done { get; private set; }

            /// <summary>Call it in each editor update.</summary>
            public void Step()
            {
                if (Done) return;
                if (!CheckSettled())
                {
                    _updates = 0;
                    return;
                }

                double now = UnityEditor.EditorApplication.timeSinceStartup;
                if (_updates == 0)
                {
                    _start = now;
                }
                _updates++;
                Done = _updates >= Updates && now - _start >= Seconds;
            }
        }
#endif

        /// <summary>Raised in edit mode after the heights of a world XZ region are written.</summary>
        internal static event Action<Rect> Changed;

        internal static void RaiseChanged(Rect worldRegion)
        {
            Changed?.Invoke(worldRegion);
        }
    }
}
