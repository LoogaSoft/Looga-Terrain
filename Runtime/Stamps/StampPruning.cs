using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// The pruning of object stamps (<see cref="LoogaObjectStamp.Pruning"/>), as the "largest first" self-pruning of
    /// Unreal PCG with randomized pruning. The pruning stamps are visited in stamp order (the hierarchy order of the stamp
    /// world). The placements of a stamp on all terrains are visited from the largest radius down. Radii in the same
    /// similarity step count as equal, and equal radii are visited in the order of a hash of their positions, so no
    /// direction wins. A placement is kept when no kept placement of this stamp or of an earlier pruning stamp is nearer
    /// than the pruning scale of this stamp times the sum of their radii. An earlier stamp wins, as a clear stamp removes
    /// only the placements of earlier stamps. A self-only stamp (<see cref="LoogaObjectStamp.PruneSelfOnly"/>) is pruned
    /// only against its own kept placements and does not prune other stamps, as the Self Pruning node of PCG. The order
    /// depends only on the stamps and the placements, so the result is the same for any tile order and update region.
    /// </summary>
    internal static class StampPruning
    {
        // Radii whose ratio is below 1 + this share can fall in one similarity step, as the radius similarity factor of
        // the PCG self-pruning.
        private const double RadiusSimilarity = 0.25;

        private struct Item
        {
            public float X;
            public float Z;
            public float Y;
            public float Radius;
            public int Prototype;
            // The place of the item in the input.
            public int Input;
            // The similarity step of the radius, and a hash of the position for the order within a step.
            public int Step;
            public uint Hash;
        }

        // The items of one stamp.
        private struct StampItems
        {
            public int Start;
            public int Count;
            public float Scale;
            public bool SelfOnly;
        }

        // The kept items in grid cells. Each size class has its own cell size, so a small plant does not search the wide
        // cells of the largest crowns for other small plants. The key is the class and the cell.
        private struct KeptGrid
        {
            // The first class holds the radii up to this value, and each further class twice the radius.
            private const float SmallestRadius = 0.25f;
            private const int Classes = 24;

            private NativeHashMap<int3, int> _cells;
            private NativeList<Kept> _items;
            private NativeArray<int> _counts;

            public KeptGrid(Allocator allocator)
            {
                _cells = new NativeHashMap<int3, int>(1024, allocator);
                _items = new NativeList<Kept>(1024, allocator);
                _counts = new NativeArray<int>(Classes, allocator);
            }

            public void Clear()
            {
                _cells.Clear();
                _items.Clear();
                for (int c = 0; c < Classes; c++)
                {
                    _counts[c] = 0;
                }
            }

            public void Add(in Item item)
            {
                int sizeClass = 0;
                while (sizeClass < Classes - 1 && item.Radius > LargestRadius(sizeClass)) sizeClass++;
                var key = new int3(sizeClass, Cell(item.X, sizeClass), Cell(item.Z, sizeClass));
                if (!_cells.TryGetValue(key, out int next)) next = -1;
                _cells[key] = _items.Length;
                _items.Add(new Kept { X = item.X, Z = item.Z, Radius = item.Radius, Next = next });
                _counts[sizeClass]++;
            }

            // True when a kept item is nearer than the scale times the sum of the radii.
            public bool Conflicts(in Item item, float scale)
            {
                for (int sizeClass = Classes - 1; sizeClass >= 0; sizeClass--)
                {
                    if (_counts[sizeClass] == 0) continue;
                    // A little more than the exact reach, so no cell is missed by rounding.
                    float search = scale * (item.Radius + LargestRadius(sizeClass)) * 1.001f + 0.01f;
                    int lastX = Cell(item.X + search, sizeClass);
                    int lastZ = Cell(item.Z + search, sizeClass);
                    for (int z = Cell(item.Z - search, sizeClass); z <= lastZ; z++)
                    {
                        for (int x = Cell(item.X - search, sizeClass); x <= lastX; x++)
                        {
                            if (!_cells.TryGetValue(new int3(sizeClass, x, z), out int index)) continue;
                            for (; index >= 0; index = _items[index].Next)
                            {
                                Kept other = _items[index];
                                float reach = scale * (item.Radius + other.Radius);
                                float dx = item.X - other.X;
                                float dz = item.Z - other.Z;
                                if (dx * dx + dz * dz < reach * reach) return true;
                            }
                        }
                    }
                }
                return false;
            }

            private static float LargestRadius(int sizeClass) => SmallestRadius * (1 << sizeClass);

            private static int Cell(float position, int sizeClass) =>
                (int)math.floor(position / (4f * LargestRadius(sizeClass)));
        }

        // A kept item in a grid cell, and the next one of the cell or -1.
        private struct Kept
        {
            public float X;
            public float Z;
            public float Radius;
            public int Next;
        }

        private struct LargestFirst : IComparer<Item>
        {
            public int Compare(Item a, Item b)
            {
                int order = b.Step.CompareTo(a.Step);
                if (order == 0) order = a.Hash.CompareTo(b.Hash);
                if (order == 0) order = b.Radius.CompareTo(a.Radius);
                if (order == 0) order = a.X.CompareTo(b.X);
                if (order == 0) order = a.Z.CompareTo(b.Z);
                if (order == 0) order = a.Y.CompareTo(b.Y);
                if (order == 0) order = a.Prototype.CompareTo(b.Prototype);
                if (order == 0) order = a.Input.CompareTo(b.Input);
                return order;
            }
        }

        /// <summary>
        /// The kept placements of each pruning stamp: for each terrain, one list for each prototype, in the order of the
        /// input.
        /// </summary>
        /// <param name="stamps">The pruning stamps in stamp order (<see cref="CompareStampOrder"/>).</param>
        /// <param name="placements">All placements of a stamp on each terrain.</param>
        internal static Dictionary<LoogaObjectStamp, Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]>>
            Prune(IReadOnlyList<LoogaObjectStamp> stamps,
                Func<LoogaObjectStamp, Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]>> placements)
        {
            var items = new NativeList<Item>(1024, Allocator.TempJob);
            var ranges = new NativeArray<StampItems>(stamps.Count, Allocator.TempJob);
            var isKept = default(NativeArray<bool>);
            try
            {
                for (int s = 0; s < stamps.Count; s++)
                {
                    int start = items.Length;
                    AddItems(stamps[s], placements(stamps[s]), ref items);
                    ranges[s] = new StampItems
                    {
                        Start = start, Count = items.Length - start, Scale = stamps[s].PruningScale,
                        SelfOnly = stamps[s].PruneSelfOnly
                    };
                }
                isKept = new NativeArray<bool>(items.Length, Allocator.TempJob);
                new PruneJob
                {
                    Items = items.AsArray(),
                    Stamps = ranges,
                    IsKept = isKept
                }.Run();

                var result =
                    new Dictionary<LoogaObjectStamp, Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]>>();
                int input = 0;
                foreach (LoogaObjectStamp stamp in stamps)
                {
                    result.Add(stamp, KeptPlacements(placements(stamp), isKept, ref input));
                }
                return result;
            }
            finally
            {
                items.Dispose();
                ranges.Dispose();
                if (isKept.IsCreated) isKept.Dispose();
            }
        }

        /// <summary>
        /// Stamp order: the order of GetComponentsInChildren from a common root (a parent before its children, siblings
        /// by index, components of one object by index).
        /// </summary>
        internal static int CompareStampOrder(Component a, Component b)
        {
            if (a == b) return 0;
            List<int> pathA = OrderPath(a);
            List<int> pathB = OrderPath(b);
            for (int i = 0; i < pathA.Count && i < pathB.Count; i++)
            {
                int order = pathA[i].CompareTo(pathB[i]);
                if (order != 0) return order;
            }
            return pathA.Count.CompareTo(pathB.Count);
        }

        // Sibling indices from the scene root down, then the component index on its object. A parent is a prefix of
        // its children, so it sorts first; the component index of a parent's own stamp is -1 below any child index.
        private static List<int> OrderPath(Component component)
        {
            var path = new List<int>();
            for (Transform transform = component.transform; transform; transform = transform.parent)
            {
                path.Add(transform.GetSiblingIndex());
            }
            path.Reverse();
            Component[] components = component.GetComponents<Component>();
            path.Add(Array.IndexOf(components, component) - components.Length);
            return path;
        }

        // Adds the placements of a stamp in the order that KeptPlacements reads.
        private static void AddItems(LoogaObjectStamp stamp,
            Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]> terrains, ref NativeList<Item> items)
        {
            float[] radii = BaseRadii(stamp, terrains);
            foreach (List<StampPlacements.Placement>[] prototypes in terrains.Values)
            {
                for (int p = 0; p < prototypes.Length; p++)
                {
                    List<StampPlacements.Placement> list = prototypes[p];
                    for (int i = 0; i < list.Count; i++)
                    {
                        StampPlacements.Placement placement = list[i];
                        float radius = radii[p] * Horizontal(placement.Scale);
                        items.Add(new Item
                        {
                            X = placement.Position.x, Z = placement.Position.z, Y = placement.Position.y, Radius = radius,
                            Prototype = p, Input = items.Length
                        });
                    }
                }
            }
        }

        private static Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]> KeptPlacements(
            Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]> terrains, NativeArray<bool> isKept,
            ref int input)
        {
            var result = new Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]>();
            foreach (KeyValuePair<UnityEngine.Terrain, List<StampPlacements.Placement>[]> pair in terrains)
            {
                var prototypes = new List<StampPlacements.Placement>[pair.Value.Length];
                for (int p = 0; p < prototypes.Length; p++)
                {
                    List<StampPlacements.Placement> list = pair.Value[p];
                    int count = 0;
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (isKept[input + i]) count++;
                    }
                    var keptList = new List<StampPlacements.Placement>(count);
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (isKept[input + i]) keptList.Add(list[i]);
                    }
                    input += list.Count;
                    prototypes[p] = keptList;
                }
                result.Add(pair.Key, prototypes);
            }
            return result;
        }

        private static float Horizontal(Vector3 scale) => Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.z));

        private static int SimilarityStep(float radius) =>
            radius > 0f ? (int)Math.Floor(Math.Log(radius) / Math.Log(1.0 + RadiusSimilarity)) : int.MinValue;

        // A hash of the position in millimetres: the same placement gets the same order in each evaluation.
        private static uint PositionHash(in Item item) => PlacementRanks.Mix(math.hash(new int3(
            (int)Math.Round(item.X * 1000.0), (int)Math.Round(item.Z * 1000.0), (int)Math.Round(item.Y * 1000.0))));

        // Visits the items of all stamps and marks the kept ones. A managed loop took 1.4 s for the trees of a large world.
        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        private struct PruneJob : IJob
        {
            public NativeArray<Item> Items;
            [ReadOnly] public NativeArray<StampItems> Stamps;
            [WriteOnly] public NativeArray<bool> IsKept;

            public void Execute()
            {
                var grid = new KeptGrid(Allocator.Temp);
                // A self-only stamp keeps its placements in a grid of its own.
                var ownGrid = new KeptGrid(Allocator.Temp);
                for (int s = 0; s < Stamps.Length; s++)
                {
                    if (Stamps[s].SelfOnly)
                    {
                        ownGrid.Clear();
                        PruneStamp(Stamps[s], ref ownGrid);
                    }
                    else
                    {
                        PruneStamp(Stamps[s], ref grid);
                    }
                }
            }

            // The scale of the stamp that places the item: a stamp sets how near it lets its placements stand to the kept
            // placements of itself and of earlier stamps.
            private void PruneStamp(in StampItems stamp, ref KeptGrid grid)
            {
                NativeArray<Item> items = Items.GetSubArray(stamp.Start, stamp.Count);
                for (int i = 0; i < items.Length; i++)
                {
                    Item item = items[i];
                    item.Step = SimilarityStep(item.Radius);
                    item.Hash = PositionHash(item);
                    items[i] = item;
                }
                items.Sort(new LargestFirst());
                for (int i = 0; i < items.Length; i++)
                {
                    Item item = items[i];
                    if (grid.Conflicts(item, stamp.Scale)) continue;

                    IsKept[item.Input] = true;
                    grid.Add(item);
                }
            }
        }

        // The pruning radius of each prototype in prefab units (PlacementFieldMaps measures the prefabs). A prototype
        // without placements or without a prefab has radius 0: it keeps its placements unless a larger one is near.
        private static float[] BaseRadii(LoogaObjectStamp stamp,
            Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]> terrains)
        {
            int count = 0;
            foreach (List<StampPlacements.Placement>[] prototypes in terrains.Values)
            {
                count = Mathf.Max(count, prototypes.Length);
            }
            var radii = new float[count];
            for (int p = 0; p < count && p < stamp.Prototypes.Count; p++)
            {
                bool any = false;
                foreach (List<StampPlacements.Placement>[] prototypes in terrains.Values)
                {
                    any |= p < prototypes.Length && prototypes[p].Count > 0;
                }
                // The count first: a read of Prefab loads the prefab.
                if (!any) continue;
                GameObject prefab = stamp.Prototypes[p].Prefab;
                if (!prefab) continue;
                Vector2 measured = PlacementFieldMaps.MeasurePrefabRadii(prefab);
                radii[p] = stamp.Pruning == PlacementPruning.Crown ? measured.x : measured.y;
            }
            return radii;
        }
    }
}
