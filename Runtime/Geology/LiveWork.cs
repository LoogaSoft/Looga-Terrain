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
        public const string CliffWalls = "Cliff walls";
        public const string Formations = "Rock formations";

        private static readonly string[] AllNames =
        {
            KitWalls, KitFormations, CliffWalls, Formations, GroundRise, RockGround, AreaMasks, Caves
        };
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
}
