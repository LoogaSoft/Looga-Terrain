using System.Collections.Generic;
using Unity.Collections;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Water surface heights on the flow grid of a tile, from the surface meshes of the active
    /// <see cref="LoogaWaterSource"/> components. <see cref="TerrainFlow"/> uses them to end the flow at standing water.
    /// </summary>
    internal sealed class FlowWaterLevels
    {
        // World-space triangles of one water surface, kept until the surface changes.
        private sealed class Surface
        {
            internal Vector3[] Vertices;
            internal int[] Triangles;
            internal Rect Bounds;
            internal int Signature;
        }

        private readonly Dictionary<LoogaWaterSource, Surface> _surfaces = new();
        private readonly List<LoogaWaterSource> _removed = new();
        private readonly HashSet<LoogaWaterSource> _seen = new();
        private int _signature;

        /// <summary>
        /// Reads the active water sources. Returns true when a water surface was added, removed or changed since the
        /// last call, so the flow maps must be measured again.
        /// </summary>
        internal bool Refresh()
        {
            int signature = 17;
            _seen.Clear();
            LoogaWaterSource[] sources = LoogaSoft.Instancing.UnityObjects.FindAllInStableOrder<LoogaWaterSource>();
            foreach (LoogaWaterSource source in sources)
            {
                if (!source.TryGetSurface(out Mesh mesh, out Matrix4x4 localToWorld) || !mesh || !mesh.isReadable)
                {
                    continue;
                }
                _seen.Add(source);
                int own = SourceSignature(source, mesh, localToWorld);
                signature = unchecked(signature * 31 + own);
                if (_surfaces.TryGetValue(source, out Surface surface) && surface.Signature == own) continue;
                _surfaces[source] = Build(mesh, localToWorld, own);
            }
            _removed.Clear();
            foreach (LoogaWaterSource source in _surfaces.Keys)
            {
                if (!_seen.Contains(source)) _removed.Add(source);
            }
            foreach (LoogaWaterSource source in _removed)
            {
                _surfaces.Remove(source);
            }
            bool changed = signature != _signature;
            _signature = signature;
            return changed;
        }

        /// <summary>
        /// Writes the highest water surface over each grid cell, or NaN. Cell (x, y) lies at origin + (x, y) * cell in
        /// world XZ. Returns false when no water covers the grid.
        /// </summary>
        internal bool Fill(NativeArray<float> levels, int size, Vector2 origin, float cell)
        {
            for (int i = 0; i < levels.Length; i++)
            {
                levels[i] = float.NaN;
            }
            var grid = new Rect(origin.x - cell, origin.y - cell, (size + 1) * cell, (size + 1) * cell);
            bool any = false;
            foreach (Surface surface in _surfaces.Values)
            {
                if (!surface.Bounds.Overlaps(grid)) continue;
                int[] triangles = surface.Triangles;
                for (int t = 0; t + 2 < triangles.Length; t += 3)
                {
                    any |= Rasterize(levels, size, origin, cell, surface.Vertices[triangles[t]],
                        surface.Vertices[triangles[t + 1]], surface.Vertices[triangles[t + 2]]);
                }
            }
            return any;
        }

        // Writes the surface height of one triangle into the cells whose centres lie in it. Returns true for a written cell.
        private static bool Rasterize(NativeArray<float> levels, int size, Vector2 origin, float cell, Vector3 a, Vector3 b,
            Vector3 c)
        {
            float minX = Mathf.Min(a.x, Mathf.Min(b.x, c.x));
            float maxX = Mathf.Max(a.x, Mathf.Max(b.x, c.x));
            float minZ = Mathf.Min(a.z, Mathf.Min(b.z, c.z));
            float maxZ = Mathf.Max(a.z, Mathf.Max(b.z, c.z));
            int x0 = Mathf.Max(0, Mathf.CeilToInt((minX - origin.x) / cell));
            int x1 = Mathf.Min(size - 1, Mathf.FloorToInt((maxX - origin.x) / cell));
            int y0 = Mathf.Max(0, Mathf.CeilToInt((minZ - origin.y) / cell));
            int y1 = Mathf.Min(size - 1, Mathf.FloorToInt((maxZ - origin.y) / cell));
            if (x0 > x1 || y0 > y1) return false;

            float denominator = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
            if (Mathf.Abs(denominator) < 1e-8f) return false;
            bool any = false;
            for (int y = y0; y <= y1; y++)
            {
                float pz = origin.y + y * cell;
                for (int x = x0; x <= x1; x++)
                {
                    float px = origin.x + x * cell;
                    float u = ((b.z - c.z) * (px - c.x) + (c.x - b.x) * (pz - c.z)) / denominator;
                    float v = ((c.z - a.z) * (px - c.x) + (a.x - c.x) * (pz - c.z)) / denominator;
                    float w = 1f - u - v;
                    if (u < 0f || v < 0f || w < 0f) continue;
                    float height = u * a.y + v * b.y + w * c.y;
                    int i = y * size + x;
                    float current = levels[i];
                    if (float.IsNaN(current) || height > current) levels[i] = height;
                    any = true;
                }
            }
            return any;
        }

        private static Surface Build(Mesh mesh, Matrix4x4 localToWorld, int signature)
        {
            Vector3[] vertices = mesh.vertices;
            float minX = float.MaxValue;
            float minZ = float.MaxValue;
            float maxX = float.MinValue;
            float maxZ = float.MinValue;
            for (int i = 0; i < vertices.Length; i++)
            {
                Vector3 world = localToWorld.MultiplyPoint3x4(vertices[i]);
                vertices[i] = world;
                minX = Mathf.Min(minX, world.x);
                minZ = Mathf.Min(minZ, world.z);
                maxX = Mathf.Max(maxX, world.x);
                maxZ = Mathf.Max(maxZ, world.z);
            }
            return new Surface
            {
                Vertices = vertices,
                Triangles = mesh.triangles,
                Bounds = Rect.MinMaxRect(minX, minZ, maxX, maxZ),
                Signature = signature
            };
        }

        // Changes when the source, its mesh or its place changes.
        private static int SourceSignature(LoogaWaterSource source, Mesh mesh, Matrix4x4 localToWorld)
        {
            unchecked
            {
                int hash = source.GetEntityId().GetHashCode();
                hash = hash * 31 + source.Revision;
                hash = hash * 31 + mesh.vertexCount;
                hash = hash * 31 + mesh.bounds.GetHashCode();
                hash = hash * 31 + localToWorld.GetHashCode();
                return hash;
            }
        }
    }
}
