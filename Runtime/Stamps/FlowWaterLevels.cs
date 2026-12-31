using System;
using System.Collections.Generic;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Water surface heights on the flow grid of a tile, from the surface meshes of the active
    /// <see cref="LoogaWaterSource"/> components. <see cref="TerrainFlow"/> uses them to end the flow at standing water.
    /// </summary>
    internal sealed class FlowWaterLevels : IDisposable
    {
        // World-space triangles of one water surface, kept until the surface changes.
        private sealed class Surface : IDisposable
        {
            internal NativeArray<Vector3> Vertices;
            internal NativeArray<int> Triangles;
            internal Rect Bounds;
            internal int Signature;

            public void Dispose()
            {
                Vertices.Dispose();
                Triangles.Dispose();
            }
        }

        // Geometry of one surface for the fill job. The arrays of the surface own the memory.
        private unsafe struct SurfaceGeometry
        {
            internal Vector3* Vertices;
            internal int* Triangles;
            internal int IndexCount;
        }

        private readonly Dictionary<LoogaWaterSource, Surface> _surfaces = new();
        private readonly List<LoogaWaterSource> _removed = new();
        private readonly HashSet<LoogaWaterSource> _seen = new();
        private int _signature;

        /// <summary>Releases the triangles. The next Refresh reads them again.</summary>
        public void Dispose()
        {
            foreach (Surface surface in _surfaces.Values)
            {
                surface.Dispose();
            }
            _surfaces.Clear();
            _signature = 0;
        }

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
                surface?.Dispose();
            }
            _removed.Clear();
            foreach (LoogaWaterSource source in _surfaces.Keys)
            {
                if (!_seen.Contains(source)) _removed.Add(source);
            }
            foreach (LoogaWaterSource source in _removed)
            {
                _surfaces[source].Dispose();
                _surfaces.Remove(source);
            }
            bool changed = signature != _signature;
            _signature = signature;
            return changed;
        }

        /// <summary>
        /// Starts a job that writes the highest water surface over each grid cell, or NaN. Cell (x, y) lies at
        /// origin + (x, y) * cell in world XZ. Complete the job before the next Refresh or Dispose.
        /// </summary>
        internal unsafe JobHandle Fill(NativeArray<float> levels, int size, Vector2 origin, float cell)
        {
            var grid = new Rect(origin.x - cell, origin.y - cell, (size + 1) * cell, (size + 1) * cell);
            // Not TempJob: the job can run for more than four frames.
            var surfaces = new NativeArray<SurfaceGeometry>(Mathf.Max(1, _surfaces.Count), Allocator.Persistent);
            int count = 0;
            foreach (Surface surface in _surfaces.Values)
            {
                if (!surface.Bounds.Overlaps(grid)) continue;
                surfaces[count++] = new SurfaceGeometry
                {
                    Vertices = (Vector3*)surface.Vertices.GetUnsafeReadOnlyPtr(),
                    Triangles = (int*)surface.Triangles.GetUnsafeReadOnlyPtr(),
                    IndexCount = surface.Triangles.Length
                };
            }
            return new FillJob
            {
                Levels = levels, Surfaces = surfaces, SurfaceCount = count, Size = size, Origin = origin, Cell = cell
            }.Schedule();
        }

        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        private unsafe struct FillJob : IJob
        {
            public NativeArray<float> Levels;
            [ReadOnly, DeallocateOnJobCompletion] public NativeArray<SurfaceGeometry> Surfaces;
            public int SurfaceCount;
            public int Size;
            public Vector2 Origin;
            public float Cell;

            public void Execute()
            {
                for (int i = 0; i < Levels.Length; i++)
                {
                    Levels[i] = float.NaN;
                }
                for (int s = 0; s < SurfaceCount; s++)
                {
                    SurfaceGeometry surface = Surfaces[s];
                    for (int t = 0; t + 2 < surface.IndexCount; t += 3)
                    {
                        Rasterize(Levels, Size, Origin, Cell, surface.Vertices[surface.Triangles[t]],
                            surface.Vertices[surface.Triangles[t + 1]], surface.Vertices[surface.Triangles[t + 2]]);
                    }
                }
            }
        }

        // Writes the surface height of one triangle into the cells whose centres lie in it.
        private static void Rasterize(NativeArray<float> levels, int size, Vector2 origin, float cell, Vector3 a, Vector3 b,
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
            if (x0 > x1 || y0 > y1) return;

            float denominator = (b.z - c.z) * (a.x - c.x) + (c.x - b.x) * (a.z - c.z);
            if (Mathf.Abs(denominator) < 1e-8f) return;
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
                }
            }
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
                Vertices = new NativeArray<Vector3>(vertices, Allocator.Persistent),
                Triangles = new NativeArray<int>(mesh.triangles, Allocator.Persistent),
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
