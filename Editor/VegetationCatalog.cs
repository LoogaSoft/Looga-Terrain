using System;
using System.Collections.Generic;
using LoogaSoft.Instancing;
using LoogaSoft.Terrain.Instances;
using UnityEngine;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>Builds a source catalog without changing terrain data or creating vegetation objects.</summary>
    public static class VegetationCatalog
    {
        public sealed class Usage
        {
            /// <summary>Terrain that uses a Detail or Tree source. Null for an Object source.</summary>
            public TerrainVegetationProvider Provider;
            /// <summary>Terrain prototype slot of a Detail or Tree source.</summary>
            public int PrototypeIndex;
            /// <summary>InstanceSet or InstanceContainer that places an Object source. Null for terrain sources.</summary>
            public Component Owner;
        }

        public sealed class Entry
        {
            public VegetationKind Kind;
            public UnityEngine.Object Source;
            public readonly List<Usage> Usages = new();
            /// <summary>Number of placements of an Object source. 0 for a terrain source.</summary>
            public int PlacementCount;

            /// <summary>Returns unique loaded placements, including slots rejected by camera culling.</summary>
            public int GetResidentCount()
            {
                if (Kind == VegetationKind.Object) return CountObjectPlacements(this, true);
                int count = 0;
                var seen = new HashSet<TerrainVegetationProvider>();
                foreach (Usage usage in Usages)
                {
                    if (usage.Provider && seen.Add(usage.Provider))
                    {
                        count += usage.Provider.GetResidentCount(Kind, Source);
                    }
                }
                return count;
            }
        }

        /// <summary>Groups terrain prototype slots by category and source asset, independent of slot ordering.</summary>
        public static List<Entry> Build(IEnumerable<TerrainVegetationProvider> providers)
        {
            return Build(providers, Array.Empty<InstanceSet>(), Array.Empty<InstanceContainer>());
        }

        /// <summary>
        /// Groups terrain prototype slots and instance prototypes by category and source asset. Object entries get
        /// their placement counts at once, because the sets and containers store them.
        /// </summary>
        public static List<Entry> Build(IEnumerable<TerrainVegetationProvider> providers, IEnumerable<InstanceSet> sets,
            IEnumerable<InstanceContainer> containers)
        {
            var entries = new List<Entry>();
            var keys = new Dictionary<(VegetationKind, UnityEngine.Object), Entry>();
            var seen = new HashSet<TerrainVegetationProvider>();
            foreach (TerrainVegetationProvider provider in providers)
            {
                if (!provider || !seen.Add(provider)) continue;
                UnityEngine.Terrain terrain = provider.Source;
                if (!terrain || !terrain.terrainData) continue;
                var data = terrain.terrainData;
                var details = data.detailPrototypes;
                for (int i = 0; i < details.Length; i++)
                {
                    UnityEngine.Object source = details[i].usePrototypeMesh
                        ? details[i].prototype : details[i].prototypeTexture;
                    Add(VegetationKind.Detail, source, provider, i, keys, entries);
                }
                var trees = data.treePrototypes;
                for (int i = 0; i < trees.Length; i++)
                {
                    Add(VegetationKind.Tree, trees[i].prefab, provider, i, keys, entries);
                }
            }
            var prototypes = new List<GameObject>();
            foreach (InstanceSet set in sets)
            {
                if (!set) continue;
                prototypes.Clear();
                set.GetPrototypes(prototypes);
                foreach (GameObject prototype in prototypes)
                {
                    AddObject(prototype, set, keys, entries);
                }
            }
            foreach (InstanceContainer container in containers)
            {
                if (container) AddObject(container.Prototype, container, keys, entries);
            }
            foreach (Entry entry in entries)
            {
                if (entry.Kind == VegetationKind.Object)
                {
                    entry.PlacementCount = CountObjectPlacements(entry, false);
                }
            }
            entries.Sort((a, b) =>
            {
                int category = a.Kind.CompareTo(b.Kind);
                return category != 0 ? category : string.Compare(a.Source.name, b.Source.name, StringComparison.OrdinalIgnoreCase);
            });
            return entries;
        }

        // Resident placements are the placements of an active owner with a renderer.
        private static int CountObjectPlacements(Entry entry, bool residentOnly)
        {
            var prototype = entry.Source as GameObject;
            int count = 0;
            foreach (Usage usage in entry.Usages)
            {
                if (usage.Owner is InstanceSet set && set)
                {
                    if (!residentOnly || (set.isActiveAndEnabled && set.Renderer != null))
                    {
                        count += set.CountPlacements(prototype);
                    }
                }
                else if (usage.Owner is InstanceContainer container && container)
                {
                    if (!residentOnly || (container.isActiveAndEnabled && container.Renderer != null))
                    {
                        count += container.PlacementCount;
                    }
                }
            }
            return count;
        }

        private static void AddObject(GameObject prototype, Component owner,
            Dictionary<(VegetationKind, UnityEngine.Object), Entry> keys, List<Entry> entries)
        {
            Add(VegetationKind.Object, prototype, null, -1, keys, entries, owner);
        }

        private static void Add(VegetationKind kind, UnityEngine.Object source, TerrainVegetationProvider provider,
            int index, Dictionary<(VegetationKind, UnityEngine.Object), Entry> keys, List<Entry> entries,
            Component owner = null)
        {
            if (!source) return;
            var key = (kind, source);
            if (!keys.TryGetValue(key, out Entry entry))
            {
                entry = new Entry { Kind = kind, Source = source };
                keys.Add(key, entry);
                entries.Add(entry);
            }
            entry.Usages.Add(new Usage { Provider = provider, PrototypeIndex = index, Owner = owner });
        }
    }
}
