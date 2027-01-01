using System;
using System.Collections.Generic;
using LoogaSoft.NativeMemory;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using Unity.Mathematics;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// The placements that the placement fields of a tile read: for each field source, the placements of the current
    /// evaluation on its terrains, else the stored result of the world.
    /// </summary>
    internal sealed class PlacementFieldSources
    {
        // The active field sources and the active stamps that can prune them (LoogaStampWorld.PlacesBeforeFields).
        internal readonly List<LoogaObjectStamp> Stamps = new();
        internal StampPlacements Current;
        internal readonly HashSet<UnityEngine.Terrain> CurrentTerrains = new();
        internal StampPlacements Stored;
        // The placements of the pruning stamps in Stamps, merged on the first read of a pruning source. The fields read
        // them only after all of them are placed.
        private StampPlacements _merged;

        /// <summary>The placements of a source on a terrain, one list for each prototype, or null when it has none.</summary>
        internal List<StampPlacements.Placement>[] Get(LoogaObjectStamp stamp, UnityEngine.Terrain terrain)
        {
            if (stamp && stamp.Prunes) return Merged().GetLists(stamp, terrain);
            if (Current != null && Current.Contains(stamp) && CurrentTerrains.Contains(terrain))
            {
                return Current.GetLists(stamp, terrain);
            }
            return Stored?.GetLists(stamp, terrain);
        }

        // A pruning stamp keeps a placement by its neighbours on all terrains and by the earlier pruning stamps, so the
        // placements of these stamps are pruned together, as the write prunes them: the placements of the current
        // evaluation on its terrains, the stored placements elsewhere. The stored placements of other stamps have no
        // effect, so a full evaluation and a region update give the same fields.
        private StampPlacements Merged()
        {
            if (_merged != null) return _merged;

            _merged = new StampPlacements();
            foreach (LoogaObjectStamp stamp in Stamps)
            {
                if (!stamp || !stamp.Prunes) continue;
                _merged.Register(stamp);
                bool current = Current != null && Current.Contains(stamp);
                if (Stored != null)
                {
                    foreach (KeyValuePair<UnityEngine.Terrain, List<StampPlacements.Placement>[]> pair in
                        Stored.RawLists(stamp))
                    {
                        if (!current || !CurrentTerrains.Contains(pair.Key)) _merged.SetLists(stamp, pair.Key, pair.Value);
                    }
                }
                if (current)
                {
                    foreach (KeyValuePair<UnityEngine.Terrain, List<StampPlacements.Placement>[]> pair in
                        Current.RawLists(stamp))
                    {
                        if (CurrentTerrains.Contains(pair.Key)) _merged.SetLists(stamp, pair.Key, pair.Value);
                    }
                }
            }
            return _merged;
        }
    }

    /// <summary>
    /// Builds the placement field map of one tile on the CPU: R = <see cref="TerrainField.Canopy"/>, G =
    /// <see cref="TerrainField.ObjectFootDistance"/> in metres, B = <see cref="TerrainField.Undergrowth"/>. The map comes from the placements of the field sources on
    /// the tile and around it. Texel centres are at tile UV (i + 0.5) / size, like the other field maps. The map stays
    /// valid until the next build or <see cref="Dispose"/>.
    /// </summary>
    internal sealed class PlacementFieldMaps : IDisposable
    {
        /// <summary>Largest foot distance, in metres. The field has this value where no footprint is nearer.</summary>
        internal const float FootReach = 12f;

        /// <summary>
        /// Distance in metres that a field source change moves the fields: the foot reach and a large crown. An update of
        /// a source grows its region by this distance.
        /// </summary>
        internal const float UpdateMargin = 32f;

        // A crown is full inside CanopyInner x radius and ends at CanopyOuter x radius.
        private const float CanopyInner = 0.5f;
        private const float CanopyOuter = 1.2f;
        // Distance in metres past a plant where the undergrowth field ends.
        private const float UndergrowthFade = 1.5f;
        // Field texels are about this size, in metres.
        private const float TargetCell = 1f;
        // Share of the mesh height from the bottom whose vertices give the footprint radius.
        private const float FootprintBand = 0.25f;
        // Largest height of the footprint band above the bottom of the mesh, in prefab units.
        private const float FootprintHeight = 2f;

        // Measured radii of the prefabs in prefab units: x crown, y footprint. A prefab edit takes effect after a domain
        // reload. Shared with the placement pruning (StampPlacements).
        private static readonly Dictionary<GameObject, Vector2> _radii = new();
        // True when the editor refused a vertex read since the last TakeRefusedRead. See TryReadVertices.
        private static bool _refusedRead;
        private readonly List<UnityEngine.Terrain> _near = new();
        private Texture2D _map;

        /// <summary>CPU time of the last build, in milliseconds. Timing checks read it.</summary>
        internal static double LastBuildMilliseconds { get; private set; }

        /// <summary>Placements that the last build read.</summary>
        internal static int LastPlacementCount { get; private set; }

        public void Dispose()
        {
            if (!_map) return;
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(_map);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(_map);
            }
            _map = null;
        }

        /// <summary>Builds the map of a tile from the sources. The terrains are the terrains of the world.</summary>
        internal Texture2D Build(in StampTile tile, PlacementFieldSources sources, IReadOnlyList<UnityEngine.Terrain> terrains)
        {
            var timer = System.Diagnostics.Stopwatch.StartNew();
            int size = Mathf.Clamp(Mathf.RoundToInt(tile.Size.x / TargetCell), 16, 2048);
            float cell = tile.Size.x / size;
            Rect tileRect = tile.WorldRect;
            Rect nearRect = Rect.MinMaxRect(tileRect.xMin - UpdateMargin, tileRect.yMin - UpdateMargin,
                tileRect.xMax + UpdateMargin, tileRect.yMax + UpdateMargin);
            _near.Clear();
            foreach (UnityEngine.Terrain terrain in terrains)
            {
                if (!terrain || !terrain.terrainData) continue;
                Vector3 position = terrain.GetPosition();
                Vector3 terrainSize = terrain.terrainData.size;
                if (nearRect.Overlaps(new Rect(position.x, position.z, terrainSize.x, terrainSize.z)))
                {
                    _near.Add(terrain);
                }
            }

            var discs = new NativeList<float4>(1024, Allocator.TempJob);
            var values = new NativeArray<float3>(size * size, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            var output = new NativeArray<half4>(size * size, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
            try
            {
                int count = 0;
                foreach (LoogaObjectStamp stamp in sources.Stamps)
                {
                    if (!stamp || !stamp.IsFieldSource) continue;
                    if (stamp.GivesCanopy)
                    {
                        count += AddDiscs(stamp, sources, tileRect, cell, CrownDisc, discs);
                    }
                    if (stamp.GivesFootprint)
                    {
                        count += AddDiscs(stamp, sources, tileRect, cell, FootprintDisc, discs);
                    }
                    if (stamp.GivesUndergrowth)
                    {
                        count += AddDiscs(stamp, sources, tileRect, cell, UndergrowthDisc, discs);
                    }
                }
                new RasterJob
                {
                    Discs = discs.AsArray(),
                    Values = values,
                    Output = output,
                    Size = size,
                    Cell = cell
                }.Run();
                if (!_map || _map.width != size)
                {
                    Dispose();
                    _map = new Texture2D(size, size, TextureFormat.RGBAHalf, false, true)
                    {
                        name = "Looga Placement Fields",
                        hideFlags = HideFlags.HideAndDontSave,
                        filterMode = FilterMode.Bilinear,
                        wrapMode = TextureWrapMode.Clamp
                    };
                }
                _map.SetPixelData(output, 0);
                _map.Apply(false, false);
                LastPlacementCount = count;
            }
            finally
            {
                discs.Dispose();
                values.Dispose();
                output.Dispose();
            }
            LastBuildMilliseconds = timer.Elapsed.TotalMilliseconds;
            return _map;
        }

        private const float CrownDisc = 0f;
        private const float FootprintDisc = 1f;
        private const float UndergrowthDisc = 2f;

        // Distance from the centre of a disc at which it ends, in the unit of the radius and the reaches.
        private static float DiscReach(float kind, float radius, float footReach, float fade) =>
            kind == CrownDisc ? radius * CanopyOuter : radius + (kind == FootprintDisc ? footReach : fade);

        // Adds the discs of the placements of a source near the tile. Canopy discs reach CanopyOuter x radius, footprint
        // discs the foot reach past the radius, undergrowth discs the fade past the radius.
        private int AddDiscs(LoogaObjectStamp stamp, PlacementFieldSources sources, Rect tileRect, float cell, float kind,
            NativeList<float4> discs)
        {
            int count = 0;
            foreach (UnityEngine.Terrain terrain in _near)
            {
                List<StampPlacements.Placement>[] lists = sources.Get(stamp, terrain);
                if (lists == null) continue;
                for (int p = 0; p < lists.Length && p < stamp.Prototypes.Count; p++)
                {
                    // The count first: a read of Prefab loads the prefab.
                    if (lists[p].Count == 0) continue;
                    GameObject prefab = stamp.Prototypes[p].Prefab;
                    if (!prefab) continue;
                    Vector2 radii = MeasureRadii(prefab);
                    float baseRadius = (kind == FootprintDisc ? radii.y : radii.x) * stamp.FieldRadiusScale;
                    if (baseRadius <= 0f) continue;
                    foreach (StampPlacements.Placement placement in lists[p])
                    {
                        float radius = baseRadius * Mathf.Max(Mathf.Abs(placement.Scale.x), Mathf.Abs(placement.Scale.z));
                        float reach = DiscReach(kind, radius, FootReach, UndergrowthFade);
                        Vector3 position = placement.Position;
                        if (position.x + reach < tileRect.xMin || position.x - reach > tileRect.xMax ||
                            position.z + reach < tileRect.yMin || position.z - reach > tileRect.yMax) continue;
                        // Texel space: texel i has its centre at i.
                        discs.Add(new float4((position.x - tileRect.xMin) / cell - 0.5f,
                            (position.z - tileRect.yMin) / cell - 0.5f, radius / cell, kind));
                        count++;
                    }
                }
            }
            return count;
        }

        /// <summary>Radius of a prefab in prefab units: of its whole width (x) and of its base (y).</summary>
        internal Vector2 Radii(GameObject prefab) => MeasureRadii(prefab);

        /// <summary>Radius of a prefab in prefab units: of its whole width (x) and of its base (y). Main thread.</summary>
        internal static Vector2 MeasurePrefabRadii(GameObject prefab) => MeasureRadii(prefab);

        // Crown radius = largest horizontal half size of the LOD 0 mesh bounds. Footprint radius = largest horizontal
        // distance from the pivot of the vertices in the lowest quarter of the mesh height, at most FootprintHeight
        // above the bottom, so the low branches of a tree do not count as its base. A player cannot read the
        // vertices of a mesh without Read/Write, so the footprint is then half the crown radius.
        private static Vector2 MeasureRadii(GameObject prefab)
        {
            if (_radii.TryGetValue(prefab, out Vector2 radii)) return radii;
            var lodGroup = prefab.GetComponentInChildren<LODGroup>();
            Renderer[] renderers = lodGroup && lodGroup.lodCount > 0
                ? lodGroup.GetLODs()[0].renderers
                : prefab.GetComponentsInChildren<Renderer>();
            Matrix4x4 toPrefab = prefab.transform.worldToLocalMatrix;
            var bounds = new Bounds();
            bool hasBounds = false;
            using var points = new LoogaList<Vector3>("Prefab radius points");
            bool keep = true;
            foreach (Renderer renderer in renderers)
            {
                if (!renderer || !renderer.TryGetComponent(out MeshFilter filter) || !filter.sharedMesh) continue;
                Mesh mesh = filter.sharedMesh;
                Matrix4x4 toLocal = toPrefab * renderer.transform.localToWorldMatrix;
                Bounds local = mesh.bounds;
                for (int corner = 0; corner < 8; corner++)
                {
                    Vector3 point = toLocal.MultiplyPoint3x4(local.center + Vector3.Scale(local.extents,
                        new Vector3((corner & 1) != 0 ? 1f : -1f, (corner & 2) != 0 ? 1f : -1f, (corner & 4) != 0 ? 1f : -1f)));
                    if (hasBounds)
                    {
                        bounds.Encapsulate(point);
                    }
                    else
                    {
                        bounds = new Bounds(point, Vector3.zero);
                        hasBounds = true;
                    }
                }
                if (!TryReadVertices(mesh, out Vector3[] vertices))
                {
                    // A refused read in the editor is not kept, so the next build measures again.
                    keep &= !Application.isEditor;
                    continue;
                }
                foreach (Vector3 vertex in vertices)
                {
                    points.Add(toLocal.MultiplyPoint3x4(vertex));
                }
            }
            float crown = hasBounds ? Mathf.Max(bounds.extents.x, bounds.extents.z) : 0f;
            float footprint = 0.5f * crown;
            if (points.Count > 0)
            {
                float bottom = float.MaxValue, top = float.MinValue;
                foreach (Vector3 point in points.AsSpan())
                {
                    bottom = Mathf.Min(bottom, point.y);
                    top = Mathf.Max(top, point.y);
                }
                float limit = bottom + Mathf.Min(FootprintBand * (top - bottom), FootprintHeight);
                footprint = 0f;
                foreach (Vector3 point in points.AsSpan())
                {
                    if (point.y <= limit) footprint = Mathf.Max(footprint, new Vector2(point.x, point.z).magnitude);
                }
            }
            radii = new Vector2(crown, footprint);
            if (keep)
            {
                _radii.Add(prefab, radii);
            }
            return radii;
        }

        /// <summary>
        /// Reads the vertices of a mesh. False in a player for a mesh without Read/Write. False also when the editor
        /// refuses the read: after an editor start, Unity refused it for some prefab meshes without Read/Write for a
        /// short time (Kubera World, 2026-11-16), and a later read of the same mesh worked. A caller must then not keep
        /// a measure of the mesh; the stamp world updates the area again (<see cref="TakeRefusedRead"/>). Main thread.
        /// </summary>
        internal static bool TryReadVertices(Mesh mesh, out Vector3[] vertices)
        {
            vertices = null;
            if (!mesh.isReadable && !Application.isEditor) return false;
            vertices = mesh.vertices;
            if (vertices.Length == mesh.vertexCount) return true;
            _refusedRead = true;
            return false;
        }

        /// <summary>True when the editor refused a vertex read since the last call.</summary>
        internal static bool TakeRefusedRead()
        {
            bool refused = _refusedRead;
            _refusedRead = false;
            return refused;
        }

        // Writes the discs into the map: canopy = largest crown cover, foot distance = smallest distance past a footprint.
        [BurstCompile(CompileSynchronously = true)]
        private struct RasterJob : IJob
        {
            // x, y = centre in texels, z = radius in texels, w = kind of the disc.
            [ReadOnly] public NativeArray<float4> Discs;
            public NativeArray<float3> Values;
            public NativeArray<half4> Output;
            public int Size;
            public float Cell;

            public void Execute()
            {
                for (int i = 0; i < Values.Length; i++)
                {
                    Values[i] = new float3(0f, FootReach, 0f);
                }
                for (int d = 0; d < Discs.Length; d++)
                {
                    float4 disc = Discs[d];
                    float kind = disc.w;
                    float radius = disc.z;
                    float reach = DiscReach(kind, radius, FootReach / Cell, UndergrowthFade / Cell);
                    int xMin = math.max(0, (int)math.floor(disc.x - reach));
                    int xMax = math.min(Size - 1, (int)math.ceil(disc.x + reach));
                    int zMin = math.max(0, (int)math.floor(disc.y - reach));
                    int zMax = math.min(Size - 1, (int)math.ceil(disc.y + reach));
                    float inner = radius * CanopyInner;
                    float outer = radius * CanopyOuter;
                    for (int z = zMin; z <= zMax; z++)
                    {
                        float dz = z - disc.y;
                        int row = z * Size;
                        for (int x = xMin; x <= xMax; x++)
                        {
                            float dx = x - disc.x;
                            float distance = math.sqrt(dx * dx + dz * dz);
                            if (distance > reach) continue;
                            float3 value = Values[row + x];
                            if (kind == CrownDisc)
                            {
                                value.x = math.max(value.x, math.smoothstep(outer, inner, distance));
                            }
                            else if (kind == UndergrowthDisc)
                            {
                                value.z = math.max(value.z, math.smoothstep(reach, radius, distance));
                            }
                            else
                            {
                                value.y = math.min(value.y, math.max(0f, distance - radius) * Cell);
                            }
                            Values[row + x] = value;
                        }
                    }
                }
                for (int i = 0; i < Values.Length; i++)
                {
                    Output[i] = new half4(new half3(Values[i]), half.zero);
                }
            }
        }
    }
}
