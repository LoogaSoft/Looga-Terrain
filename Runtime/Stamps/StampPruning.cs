using System;
using System.Collections.Generic;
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
            public int List;
            public int Index;
            // The similarity step of the radius, and a hash of the position for the order within a step.
            public int Step;
            public uint Hash;
        }

        private static readonly Comparison<Item> LargestFirst = (a, b) =>
        {
            int order = b.Step.CompareTo(a.Step);
            if (order == 0) order = a.Hash.CompareTo(b.Hash);
            if (order == 0) order = b.Radius.CompareTo(a.Radius);
            if (order == 0) order = a.X.CompareTo(b.X);
            if (order == 0) order = a.Z.CompareTo(b.Z);
            if (order == 0) order = a.Y.CompareTo(b.Y);
            if (order == 0) order = a.Prototype.CompareTo(b.Prototype);
            return order;
        };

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
            // The grid cell covers the largest reach of any pair: 2 x the largest scale x the largest radius.
            var radii = new float[stamps.Count][];
            float largest = 0f;
            float largestScale = 0f;
            for (int s = 0; s < stamps.Count; s++)
            {
                radii[s] = BaseRadii(stamps[s], placements(stamps[s]));
                largestScale = Mathf.Max(largestScale, stamps[s].PruningScale);
                foreach (List<StampPlacements.Placement>[] lists in placements(stamps[s]).Values)
                {
                    for (int p = 0; p < lists.Length; p++)
                    {
                        foreach (StampPlacements.Placement placement in lists[p])
                        {
                            largest = Mathf.Max(largest, radii[s][p] * Horizontal(placement.Scale));
                        }
                    }
                }
            }
            float cell = Mathf.Max(2f * largestScale * largest, 0.01f);
            var grid = new Dictionary<(int, int), List<Item>>();
            var result = new Dictionary<LoogaObjectStamp, Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]>>();
            for (int s = 0; s < stamps.Count; s++)
            {
                // A self-only stamp keeps its placements in a grid of its own.
                Dictionary<(int, int), List<Item>> stampGrid =
                    stamps[s].PruneSelfOnly ? new Dictionary<(int, int), List<Item>>() : grid;
                result.Add(stamps[s], PruneStamp(stamps[s], placements(stamps[s]), radii[s], cell, stampGrid));
            }
            return result;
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

        private static Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]> PruneStamp(
            LoogaObjectStamp stamp, Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]> terrains,
            float[] radii, float cell, Dictionary<(int, int), List<Item>> grid)
        {
            var lists = new List<List<StampPlacements.Placement>>();
            var items = new List<Item>();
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
                            X = placement.Position.x,
                            Z = placement.Position.z,
                            Y = placement.Position.y,
                            Radius = radius,
                            Prototype = p,
                            List = lists.Count,
                            Index = i,
                            Step = SimilarityStep(radius),
                            Hash = PositionHash(placement.Position)
                        });
                    }
                    lists.Add(list);
                }
            }
            items.Sort(LargestFirst);

            float scale = stamp.PruningScale;
            var kept = new bool[lists.Count][];
            for (int l = 0; l < lists.Count; l++)
            {
                kept[l] = new bool[lists[l].Count];
            }
            foreach (Item item in items)
            {
                int cx = Mathf.FloorToInt(item.X / cell);
                int cz = Mathf.FloorToInt(item.Z / cell);
                if (Conflicts(grid, item, cx, cz, scale)) continue;

                kept[item.List][item.Index] = true;
                if (!grid.TryGetValue((cx, cz), out List<Item> keptInCell))
                {
                    keptInCell = new List<Item>();
                    grid.Add((cx, cz), keptInCell);
                }
                keptInCell.Add(item);
            }

            var result = new Dictionary<UnityEngine.Terrain, List<StampPlacements.Placement>[]>();
            int next = 0;
            foreach (KeyValuePair<UnityEngine.Terrain, List<StampPlacements.Placement>[]> pair in terrains)
            {
                var prototypes = new List<StampPlacements.Placement>[pair.Value.Length];
                for (int p = 0; p < prototypes.Length; p++, next++)
                {
                    List<StampPlacements.Placement> list = lists[next];
                    var keptList = new List<StampPlacements.Placement>(list.Count);
                    for (int i = 0; i < list.Count; i++)
                    {
                        if (kept[next][i]) keptList.Add(list[i]);
                    }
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
        private static uint PositionHash(Vector3 position) => PlacementRanks.Mix(math.hash(new int3(
            (int)Math.Round(position.x * 1000.0), (int)Math.Round(position.z * 1000.0),
            (int)Math.Round(position.y * 1000.0))));

        // The scale of the stamp that places the item: a stamp sets how near it lets its placements stand to the kept
        // placements of itself and of earlier stamps.
        private static bool Conflicts(Dictionary<(int, int), List<Item>> grid, in Item item, int cx, int cz, float scale)
        {
            for (int z = cz - 1; z <= cz + 1; z++)
            {
                for (int x = cx - 1; x <= cx + 1; x++)
                {
                    if (!grid.TryGetValue((x, z), out List<Item> keptInCell)) continue;

                    foreach (Item other in keptInCell)
                    {
                        float reach = scale * (item.Radius + other.Radius);
                        float dx = item.X - other.X;
                        float dz = item.Z - other.Z;
                        if (dx * dx + dz * dz < reach * reach) return true;
                    }
                }
            }
            return false;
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
