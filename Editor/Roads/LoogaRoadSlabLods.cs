using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using LoogaSoft.Terrain.Geology;
using Unity.Collections;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Roads.Editor
{
    /// <summary>
    /// Far levels of detail of the road slabs. A LODGroup selects a level from the screen size of the whole object, so a
    /// slab of several hundred meters never left its full mesh. Each slab is cut into chunks on a world grid, and each
    /// chunk gets coarser meshes. The slab object keeps its full mesh for the live update and the build comparison, but
    /// its own renderer is off: the chunks draw the slab.
    /// </summary>
    /// <remarks>
    /// The chunk meshes are sub-assets of the slab mesh, and Unity writes a changed asset also when the scene is not
    /// saved. So a chunk mesh keeps its file ID over a new build, and unused chunk meshes go only with a scene save. The
    /// saved scene then always finds its meshes.
    /// </remarks>
    [InitializeOnLoad]
    internal static class LoogaRoadSlabLods
    {
        // Side of a chunk cell in meters.
        private const float ChunkSize = 50f;
        // Largest quadric error (squared meters) of each coarser level, and the camera distance where it starts.
        private static readonly double[] LevelErrors = { 0.02 * 0.02, 0.08 * 0.08 };
        private static readonly float[] LevelDistances = { 120f, 350f };
        // A chunk stops drawing at this distance. The roads stay visible over the whole world.
        private const float CullDistance = 20000f;
        // Field of view in degrees that converts the switch distances to LODGroup screen heights.
        private const float ReferenceFieldOfView = 60f;
        // A detail value far outside the real values. A collapse that moves a locked vertex then always costs too much.
        private const float LockedDetail = 1000f;
        internal const string ChunkPrefix = "Chunk ";

        // The slab meshes with new chunks since the last scene save.
        private static readonly HashSet<Mesh> NewChunks = new HashSet<Mesh>();
        // The target path of the scene save that runs now.
        private static string _savingPath;

        static LoogaRoadSlabLods()
        {
            EditorSceneManager.sceneSaving += (scene, path) => _savingPath = path;
            EditorSceneManager.sceneSaved += OnSceneSaved;
        }

        /// <summary>
        /// Brings the chunks and their levels of detail of one slab up to date with its full mesh. A chunk whose triangles
        /// did not change keeps its objects and meshes, so a small change of a long road costs only the chunks at the change.
        /// The chunk meshes are sub-assets of the slab mesh asset. Returns true when the slab has other chunks, meshes or
        /// submeshes than before, so the scene must be saved.
        /// </summary>
        public static bool Apply(Transform slab, Mesh full, Material material, LoogaRoadNetwork network,
            bool rebuildAll = false)
        {
            var before = new HashSet<(string, string, Mesh, int)>();
            AddLevels(slab, before);
            if (slab.TryGetComponent(out MeshRenderer slabRenderer))
            {
                // The chunks take the material of the slab, which can differ from the network material.
                if (slabRenderer.sharedMaterial)
                {
                    material = slabRenderer.sharedMaterial;
                }
                slabRenderer.enabled = false;
            }

            Dictionary<string, Transform> oldChunks = Chunks(slab);
            // The meshes of the asset. They load only when a chunk changed.
            Dictionary<string, Mesh> meshes = null;
            using (var source = new SourceMesh(full))
            {
                foreach (KeyValuePair<long, List<int>[]> cell in SplitIntoCells(source, slab.position))
                {
                    string name = ChunkPrefix + (int)(cell.Key >> 32) + " " + (int)cell.Key;
                    var chunk = new ChunkMesh(source, cell.Value);
                    int place = -1;
                    if (oldChunks.TryGetValue(name, out Transform old))
                    {
                        oldChunks.Remove(name);
                        if (!rebuildAll && IsCurrent(old, chunk, material)) continue;

                        place = old.GetSiblingIndex();
                        Object.DestroyImmediate(old.gameObject);
                    }
                    meshes ??= ChunkMeshes(full);
                    Transform built = BuildChunk(slab, name, chunk, full, meshes, material, network);
                    if (place >= 0)
                    {
                        built.SetSiblingIndex(place);
                    }
                }
            }
            foreach (Transform old in oldChunks.Values)
            {
                Object.DestroyImmediate(old.gameObject);
            }
            if (meshes != null || oldChunks.Count > 0)
            {
                NewChunks.Add(full);
                EditorUtility.SetDirty(full);
            }
            var after = new HashSet<(string, string, Mesh, int)>();
            AddLevels(slab, after);
            return !before.SetEquals(after);
        }

        // Makes the object of a chunk with all its levels. A chunk mesh that the asset has already gets the new shape.
        private static Transform BuildChunk(Transform slab, string name, ChunkMesh chunk, Mesh full,
            Dictionary<string, Mesh> meshes, Material material, LoogaRoadNetwork network)
        {
            var chunkObject = new GameObject(name);
            chunkObject.transform.SetParent(slab, false);
            chunkObject.isStatic = slab.gameObject.isStatic;
            var lods = new LOD[LevelErrors.Length + 1];
            for (int level = 0; level < lods.Length; level++)
            {
                string meshName = full.name + " " + name + " LOD" + level;
                bool exists = meshes.TryGetValue(meshName, out Mesh mesh);
                if (!exists)
                {
                    mesh = new Mesh { name = meshName };
                }
                if (level == 0)
                {
                    chunk.Fill(mesh);
                }
                else
                {
                    chunk.Reduce(mesh, LevelErrors[level - 1]);
                }
                if (exists)
                {
                    EditorUtility.SetDirty(mesh);
                }
                else
                {
                    AssetDatabase.AddObjectToAsset(mesh, full);
                }
                MeshRenderer renderer = AddLevel(chunkObject.transform, "LOD" + level, mesh, material);
                network.ApplyGround(renderer);
                // Provisional heights in falling order: SetLODs rejects equal heights. The real heights need the
                // group size, which the group knows only after it has its renderers.
                lods[level] = new LOD(0.5f / (level + 1), new Renderer[] { renderer });
            }
            var group = chunkObject.AddComponent<LODGroup>();
            group.fadeMode = LODFadeMode.None;
            group.SetLODs(lods);
            group.RecalculateBounds();
            SetSwitchDistances(group, lods);
            return chunkObject.transform;
        }

        // True when the chunk object has all its levels with this material and its full level is the given chunk. The
        // coarser levels follow from the full level.
        private static bool IsCurrent(Transform chunkObject, ChunkMesh chunk, Material material)
        {
            if (!chunkObject.TryGetComponent(out LODGroup _) || chunkObject.childCount != LevelErrors.Length + 1) return false;

            Mesh fullLevel = null;
            foreach (Transform level in chunkObject)
            {
                if (!level.TryGetComponent(out MeshFilter filter) || !filter.sharedMesh ||
                    !level.TryGetComponent(out MeshRenderer renderer) || renderer.sharedMaterial != material) return false;

                if (level.name == "LOD0")
                {
                    fullLevel = filter.sharedMesh;
                }
            }
            return fullLevel && chunk.Matches(fullLevel);
        }

        /// <summary>
        /// Makes the chunks of every slab of the network again from the slab meshes, without a new build of the slabs.
        /// </summary>
        public static string ApplyAll(LoogaRoadNetwork network)
        {
            if (!network.SlabRoot) return "The road network has no slab root.";

            int slabs = 0;
            int chunks = 0;
            foreach (Transform slab in network.SlabRoot)
            {
                if (!slab.TryGetComponent(out MeshFilter filter) || !filter.sharedMesh) continue;

                Apply(slab, filter.sharedMesh, network.SlabMaterial, network);
                slabs++;
                chunks += slab.GetComponentsInChildren<LODGroup>().Length;
            }
            EditorSceneManager.MarkSceneDirty(network.gameObject.scene);
            return slabs + " slabs, " + chunks + " chunks with " + (LevelErrors.Length + 1) + " levels.";
        }

        [MenuItem("CONTEXT/LoogaRoadNetwork/Build Slab Levels Of Detail")]
        private static void ApplyAllFromMenu(MenuCommand command)
        {
            Debug.Log(ApplyAll((LoogaRoadNetwork)command.context));
        }

        /// <summary>True when the slab has chunks and each of their levels has a mesh.</summary>
        public static bool HasChunks(Transform slab)
        {
            bool found = false;
            foreach (Transform child in slab)
            {
                if (!child.name.StartsWith(ChunkPrefix)) continue;
                found = true;
                foreach (MeshFilter level in child.GetComponentsInChildren<MeshFilter>(true))
                {
                    if (!level.sharedMesh) return false;
                }
            }
            return found;
        }

        // The saved scene refers only to the meshes that the slabs have now.
        private static void OnSceneSaved(Scene scene)
        {
            // A saved copy of the scene does not change the scene file.
            if (_savingPath != scene.path) return;

            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (LoogaRoadNetwork network in root.GetComponentsInChildren<LoogaRoadNetwork>(true))
                {
                    if (!network.SlabRoot) continue;

                    foreach (Transform slab in network.SlabRoot)
                    {
                        if (!slab.TryGetComponent(out MeshFilter filter) || !NewChunks.Remove(filter.sharedMesh)) continue;

                        RemoveUnusedMeshes(slab, filter.sharedMesh);
                    }
                }
            }
        }

        private static void RemoveUnusedMeshes(Transform slab, Mesh full)
        {
            var used = new HashSet<Object>();
            foreach (MeshFilter filter in slab.GetComponentsInChildren<MeshFilter>(true))
            {
                used.Add(filter.sharedMesh);
            }
            foreach (Mesh mesh in ChunkMeshes(full).Values)
            {
                if (used.Contains(mesh)) continue;

                Object.DestroyImmediate(mesh, true);
                EditorUtility.SetDirty(full);
            }
        }

        // The chunk, the level, the mesh and the material count of each level of the slab.
        private static void AddLevels(Transform slab, HashSet<(string, string, Mesh, int)> levels)
        {
            foreach (Transform chunk in slab)
            {
                if (!chunk.name.StartsWith(ChunkPrefix)) continue;

                foreach (MeshFilter level in chunk.GetComponentsInChildren<MeshFilter>(true))
                {
                    int materials = level.TryGetComponent(out MeshRenderer renderer) ? renderer.sharedMaterials.Length : 0;
                    levels.Add((chunk.name, level.name, level.sharedMesh, materials));
                }
            }
        }

        // The chunk objects of the slab by name. A second object with the same name goes.
        private static Dictionary<string, Transform> Chunks(Transform slab)
        {
            var chunks = new Dictionary<string, Transform>();
            for (int index = slab.childCount - 1; index >= 0; index--)
            {
                Transform child = slab.GetChild(index);
                if (child.name.StartsWith(ChunkPrefix) && !chunks.TryAdd(child.name, child))
                {
                    Object.DestroyImmediate(child.gameObject);
                }
            }
            return chunks;
        }

        // The chunk meshes of the slab asset by name.
        private static Dictionary<string, Mesh> ChunkMeshes(Mesh full)
        {
            var meshes = new Dictionary<string, Mesh>();
            string path = AssetDatabase.GetAssetPath(full);
            if (string.IsNullOrEmpty(path)) return meshes;

            // Asset representations are only the imported sub-assets. They miss the meshes since the last save.
            foreach (Object item in AssetDatabase.LoadAllAssetsAtPath(path))
            {
                if (item is Mesh mesh && mesh != full)
                {
                    meshes.TryAdd(mesh.name, mesh);
                }
            }
            return meshes;
        }

        private static MeshRenderer AddLevel(Transform chunk, string name, Mesh mesh, Material material)
        {
            var level = new GameObject(name);
            level.transform.SetParent(chunk, false);
            level.isStatic = chunk.gameObject.isStatic;
            level.AddComponent<MeshFilter>().sharedMesh = mesh;
            var renderer = level.AddComponent<MeshRenderer>();
            renderer.sharedMaterials = Enumerable.Repeat(material, mesh.subMeshCount).ToArray();
            // As the full slab: a 10 cm slab casts no useful shadow.
            renderer.shadowCastingMode = ShadowCastingMode.Off;
            renderer.receiveShadows = true;
            return renderer;
        }

        // LODGroup heights are screen shares of the group size. The heights come from distances, so a small chunk at
        // a slab end switches at the same distance as a full chunk.
        private static void SetSwitchDistances(LODGroup group, LOD[] lods)
        {
            float size = Mathf.Max(group.size, 0.01f);
            float screen = 2f * Mathf.Tan(0.5f * ReferenceFieldOfView * Mathf.Deg2Rad);
            for (int level = 0; level < lods.Length; level++)
            {
                float distance = level < LevelDistances.Length ? LevelDistances[level] : CullDistance;
                lods[level].screenRelativeTransitionHeight = size / (distance * screen);
            }
            group.SetLODs(lods);
        }

        // The triangles of each world grid cell, by submesh. A triangle belongs to the cell of its center.
        private static Dictionary<long, List<int>[]> SplitIntoCells(SourceMesh source, Vector3 origin)
        {
            var cells = new Dictionary<long, List<int>[]>();
            ReadOnlySpan<Vector3> vertices = source.Vertices.AsReadOnlySpan();
            for (int submesh = 0; submesh < source.Submeshes.Length; submesh++)
            {
                ReadOnlySpan<int> triangles = source.Submeshes[submesh].AsReadOnlySpan();
                for (int corner = 0; corner < triangles.Length; corner += 3)
                {
                    int a = triangles[corner], b = triangles[corner + 1], c = triangles[corner + 2];
                    Vector3 center = (vertices[a] + vertices[b] + vertices[c]) / 3f + origin;
                    long key = ((long)Mathf.FloorToInt(center.x / ChunkSize) << 32) |
                        (uint)Mathf.FloorToInt(center.z / ChunkSize);
                    if (!cells.TryGetValue(key, out List<int>[] lists))
                    {
                        lists = new List<int>[source.Submeshes.Length];
                        cells.Add(key, lists);
                    }
                    List<int> list = lists[submesh] ??= new List<int>();
                    list.Add(a);
                    list.Add(b);
                    list.Add(c);
                }
            }
            return cells;
        }

        // The vertex data of a mesh in native memory. A stream that the mesh does not have is empty. The normals and
        // tangents come from the full slab mesh, so the chunk borders shade without a seam.
        private sealed class SourceMesh : IDisposable
        {
            public readonly NativeArray<Vector3> Vertices;
            public readonly NativeArray<Vector3> Normals;
            public readonly NativeArray<Vector4> Tangents;
            public readonly NativeArray<Vector2> Uv0;
            public readonly NativeArray<Vector4> Road;
            public readonly NativeArray<Color32> Joins;
            public readonly NativeArray<int>[] Submeshes;

            public SourceMesh(Mesh mesh)
            {
                using Mesh.MeshDataArray array = MeshUtility.AcquireReadOnlyMeshData(mesh);
                Mesh.MeshData data = array[0];
                Vertices = Stream<Vector3>(data, VertexAttribute.Position);
                Normals = Stream<Vector3>(data, VertexAttribute.Normal);
                Tangents = Stream<Vector4>(data, VertexAttribute.Tangent);
                Uv0 = Stream<Vector2>(data, VertexAttribute.TexCoord0);
                Road = Stream<Vector4>(data, VertexAttribute.TexCoord1);
                Joins = Stream<Color32>(data, VertexAttribute.Color);
                if (Vertices.Length > 0) data.GetVertices(Vertices);
                if (Normals.Length > 0) data.GetNormals(Normals);
                if (Tangents.Length > 0) data.GetTangents(Tangents);
                if (Uv0.Length > 0) data.GetUVs(0, Uv0);
                if (Road.Length > 0) data.GetUVs(1, Road);
                if (Joins.Length > 0) data.GetColors(Joins);
                Submeshes = new NativeArray<int>[data.subMeshCount];
                for (int submesh = 0; submesh < Submeshes.Length; submesh++)
                {
                    Submeshes[submesh] = Buffer<int>(data.GetSubMesh(submesh).indexCount);
                    if (Submeshes[submesh].Length > 0) data.GetIndices(Submeshes[submesh], submesh);
                }
            }

            public void Dispose()
            {
                Vertices.Dispose();
                Normals.Dispose();
                Tangents.Dispose();
                Uv0.Dispose();
                Road.Dispose();
                Joins.Dispose();
                foreach (NativeArray<int> submesh in Submeshes)
                {
                    submesh.Dispose();
                }
            }

            private static NativeArray<T> Stream<T>(Mesh.MeshData data, VertexAttribute attribute) where T : unmanaged
            {
                return Buffer<T>(data.HasVertexAttribute(attribute) ? data.vertexCount : 0);
            }

            private static NativeArray<T> Buffer<T>(int length) where T : unmanaged
            {
                return new NativeArray<T>(length, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
            }
        }

        // The vertices and triangles of one chunk. The vertices of the chunk border are copies of the slab vertices, so
        // the neighbor chunks meet at the same positions.
        private sealed class ChunkMesh
        {
            private readonly List<int> _sourceIndices = new List<int>();
            private readonly List<int[]> _submeshes = new List<int[]>();
            private readonly SourceMesh _source;

            public ChunkMesh(SourceMesh source, List<int>[] submeshes)
            {
                _source = source;
                var remap = new Dictionary<int, int>();
                foreach (List<int> triangles in submeshes)
                {
                    if (triangles == null) continue;

                    var local = new int[triangles.Count];
                    for (int corner = 0; corner < local.Length; corner++)
                    {
                        int vertex = triangles[corner];
                        if (!remap.TryGetValue(vertex, out int index))
                        {
                            index = _sourceIndices.Count;
                            remap.Add(vertex, index);
                            _sourceIndices.Add(vertex);
                        }
                        local[corner] = index;
                    }
                    _submeshes.Add(local);
                }
            }

            /// <summary>True when the mesh is the full level of this chunk, value for value.</summary>
            public bool Matches(Mesh mesh)
            {
                if (mesh.vertexCount != _sourceIndices.Count || mesh.subMeshCount != _submeshes.Count) return false;

                using var built = new SourceMesh(mesh);
                for (int submesh = 0; submesh < _submeshes.Count; submesh++)
                {
                    if (!built.Submeshes[submesh].AsReadOnlySpan().SequenceEqual(_submeshes[submesh])) return false;
                }
                // Fill keeps the order of the source indices.
                return Same(_source.Vertices, built.Vertices) && Same(_source.Normals, built.Normals) &&
                    Same(_source.Tangents, built.Tangents) && Same(_source.Uv0, built.Uv0) &&
                    Same(_source.Road, built.Road) && Same(_source.Joins, built.Joins);
            }

            // Compares the bits, so a value that is not a number equals itself.
            private bool Same<T>(NativeArray<T> stream, NativeArray<T> built) where T : unmanaged
            {
                if (stream.Length == 0 || built.Length == 0) return stream.Length == built.Length;

                using NativeArray<T> picked = Pick(stream, _sourceIndices);
                return MemoryMarshal.AsBytes(picked.AsReadOnlySpan())
                    .SequenceEqual(MemoryMarshal.AsBytes(built.AsReadOnlySpan()));
            }

            public void Fill(Mesh mesh)
            {
                Build(mesh, _submeshes);
            }

            // Each submesh reduces alone. The vertices of its open edges stay: the slab edge at the ground, the chunk
            // border and the tile border between submeshes. The neighbor chunks and levels then meet without cracks.
            public void Reduce(Mesh mesh, double errorLimit)
            {
                var reduced = new List<int[]>();
                using NativeArray<Vector3> positions = Pick(_source.Vertices, _sourceIndices);
                using var details = new NativeArray<float>(_sourceIndices.Count, Allocator.TempJob);
                foreach (int[] triangles in _submeshes)
                {
                    LockOpenEdges(triangles, details);
                    using var input = new NativeArray<int>(triangles, Allocator.TempJob);
                    using NativeList<int> result = RockDecimator.Reduce(positions.Reinterpret<float3>(), details, input,
                        errorLimit);
                    reduced.Add(result.AsArray().ToArray());
                }
                Build(mesh, reduced);
            }

            // Each locked vertex has its own detail value, so no collapse can move it.
            private static void LockOpenEdges(int[] triangles, NativeArray<float> details)
            {
                details.AsSpan().Clear();
                var edges = new Dictionary<long, int>();
                for (int corner = 0; corner < triangles.Length; corner += 3)
                {
                    for (int side = 0; side < 3; side++)
                    {
                        long key = EdgeKey(triangles[corner + side], triangles[corner + (side + 1) % 3]);
                        edges[key] = edges.TryGetValue(key, out int count) ? count + 1 : 1;
                    }
                }
                foreach (KeyValuePair<long, int> edge in edges)
                {
                    if (edge.Value != 1) continue;

                    int a = (int)(edge.Key >> 32);
                    int b = (int)edge.Key;
                    details[a] = LockedDetail + a;
                    details[b] = LockedDetail + b;
                }
            }

            private static long EdgeKey(int a, int b)
            {
                return a < b ? ((long)a << 32) | (uint)b : ((long)b << 32) | (uint)a;
            }

            // The mesh gets only the vertices that the triangles use.
            private void Build(Mesh mesh, List<int[]> submeshes)
            {
                var used = new Dictionary<int, int>();
                var order = new List<int>();
                var compact = new List<int[]>();
                foreach (int[] triangles in submeshes)
                {
                    var local = new int[triangles.Length];
                    for (int corner = 0; corner < triangles.Length; corner++)
                    {
                        if (!used.TryGetValue(triangles[corner], out int index))
                        {
                            index = order.Count;
                            used.Add(triangles[corner], index);
                            order.Add(_sourceIndices[triangles[corner]]);
                        }
                        local[corner] = index;
                    }
                    compact.Add(local);
                }

                mesh.Clear(false);
                mesh.indexFormat = IndexFormat.UInt32;
                using (NativeArray<Vector3> vertices = Pick(_source.Vertices, order)) mesh.SetVertices(vertices);
                // SaveMesh writes all of these, but an older slab asset can miss a stream.
                if (_source.Normals.Length > 0)
                {
                    using NativeArray<Vector3> normals = Pick(_source.Normals, order);
                    mesh.SetNormals(normals);
                }
                if (_source.Tangents.Length > 0)
                {
                    using NativeArray<Vector4> tangents = Pick(_source.Tangents, order);
                    mesh.SetTangents(tangents);
                }
                if (_source.Uv0.Length > 0)
                {
                    using NativeArray<Vector2> uvs = Pick(_source.Uv0, order);
                    mesh.SetUVs(0, uvs);
                }
                if (_source.Road.Length > 0)
                {
                    using NativeArray<Vector4> road = Pick(_source.Road, order);
                    mesh.SetUVs(1, road);
                }
                if (_source.Joins.Length > 0)
                {
                    using NativeArray<Color32> joins = Pick(_source.Joins, order);
                    mesh.SetColors(joins);
                }
                mesh.subMeshCount = compact.Count;
                for (int submesh = 0; submesh < compact.Count; submesh++)
                {
                    mesh.SetTriangles(compact[submesh], submesh);
                }
                mesh.RecalculateBounds();
            }

            // The values of a slab stream at the given slab vertices.
            private static NativeArray<T> Pick<T>(NativeArray<T> stream, List<int> vertices) where T : unmanaged
            {
                var values = new NativeArray<T>(vertices.Count, Allocator.TempJob, NativeArrayOptions.UninitializedMemory);
                ReadOnlySpan<T> from = stream.AsReadOnlySpan();
                Span<T> to = values.AsSpan();
                for (int index = 0; index < to.Length; index++)
                {
                    to[index] = from[vertices[index]];
                }
                return values;
            }
        }
    }
}
