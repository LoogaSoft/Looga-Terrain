using System.Collections.Generic;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>A live part of the terrain that updates in the editor when its inputs change.</summary>
    internal interface ILiveWork
    {
        /// <summary>One of the names in <see cref="LiveWork"/>.</summary>
        string WorkName { get; }

        /// <summary>
        /// True while work waits to start or runs. It must become false on its own, also when the work cannot run.
        /// </summary>
        bool HasPendingWork { get; }
    }

    /// <summary>
    /// The enabled live parts. The editor activity reads them, so the load is not settled while one of them has work.
    /// </summary>
    internal static class LiveWork
    {
        public const string KitWalls = "Kit walls";
        public const string KitFormations = "Kit formations";
        public const string GroundRise = "Ground rise";
        public const string RockGround = "Rock ground masks";
        public const string AreaMasks = "Area masks";
        public const string Caves = "Caves";
        public const string CaveLinings = "Cave rock linings";
        public const string CliffWalls = "Cliff walls";
        public const string Formations = "Rock formations";
        public const string VirtualGeometry = "Rock virtual geometry";

        private static readonly string[] AllNames =
        {
            KitWalls, KitFormations, CliffWalls, Formations, GroundRise, RockGround, AreaMasks, Caves, CaveLinings,
            VirtualGeometry
        };

        /// <summary>The kit rock: walls and formations of kit pieces.</summary>
        public static readonly string[] KitRock = { KitWalls, KitFormations };

        /// <summary>All rock formations.</summary>
        public static readonly string[] AllFormations = { KitFormations, Formations };

        /// <summary>The parts that change the terrain heights or stand on them: rock walls, formations, ground rise.</summary>
        public static readonly string[] HeightWork = { KitWalls, KitFormations, CliffWalls, Formations, GroundRise };
        private static readonly List<ILiveWork> Items = new();

        public static IReadOnlyList<string> Names => AllNames;

        public static void Add(ILiveWork item)
        {
            if (!Items.Contains(item)) Items.Add(item);
        }

        public static void Remove(ILiveWork item)
        {
            Items.Remove(item);
        }

        /// <summary>True when a part with one of these names has pending work.</summary>
        public static bool AnyPending(string[] names)
        {
            foreach (ILiveWork item in Items)
            {
                if (System.Array.IndexOf(names, item.WorkName) >= 0 && item.HasPendingWork) return true;
            }
            return false;
        }

        /// <summary>The number of parts with this name that have pending work.</summary>
        public static int CountPending(string name)
        {
            int count = 0;
            foreach (ILiveWork item in Items)
            {
                if (ReferenceEquals(item.WorkName, name) && item.HasPendingWork) count++;
            }
            return count;
        }
    }

#if UNITY_EDITOR
    /// <summary>
    /// The main thread time that the ground checks of all rock and the builds of rock formations share in one editor update.
    /// </summary>
    internal static class KitGroundChecks
    {
        private const double Budget = 0.03;
        // Slow editor updates, for example while the plants load, give the checks this share of their time.
        private const double SlowUpdateShare = 0.25;
        private const double MaximumBudget = 0.15;
        // One check finds incomplete ground for all kit rock, so no other check runs in this time.
        private const double Retry = 0.05;
        private static double _budget = Budget;
        private static double _lastUpdate;
        private static double _start = -1.0;
        private static double _next;

        [UnityEditor.InitializeOnLoadMethod]
        private static void WatchUpdates()
        {
            UnityEditor.EditorApplication.update += () =>
            {
                double now = UnityEditor.EditorApplication.timeSinceStartup;
                double share = _lastUpdate > 0.0 ? (now - _lastUpdate) * SlowUpdateShare : 0.0;
                _budget = System.Math.Min(System.Math.Max(share, Budget), MaximumBudget);
                _lastUpdate = now;
                _start = -1.0;
            };
        }

        /// <summary>True while this editor update has time for one more check.</summary>
        public static bool HasTime()
        {
            double now = UnityEditor.EditorApplication.timeSinceStartup;
            if (now < _next) return false;
            if (_start < 0.0) _start = now;
            return now - _start < _budget;
        }

        /// <summary>Stops the checks for a short time, because the ground is not complete.</summary>
        public static void Wait()
        {
            _next = UnityEditor.EditorApplication.timeSinceStartup + Retry;
        }
    }
#endif
}
