using System;
using System.Collections.Generic;
using LoogaSoft.Terrain.Surface;
using LoogaSoft.VirtualGeometry;
using UnityEngine;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain.Geology
{
    // The virtual geometry of the rock chunks of one generator output (LoogaGeneratedVirtualGeometry). The owner adds
    // its chunks (a chunk object with a LOD group of three level renderers) and calls Apply after the build or the load.
    // A chunk on virtual geometry is one instance with its finest rock mesh. It keeps its collider (a position-only copy
    // of level 1) and, when its cover draws, renderers for the terrain cover only. A chunk with noise cut-aways or in the
    // area of a cave entrance draws with a masked material copy, which clips the same pixels as the mesh passes.
    internal sealed class RockFaceVirtualChunks
    {
        private readonly List<Chunk> _chunks = new();
        // Renderers that draw only the terrain cover of a virtual geometry chunk.
        private readonly HashSet<MeshRenderer> _coverRenderers = new();
        // Renderers that do not draw, in a hidden LOD group with the level meshes of each virtual geometry chunk, for
        // tools that read the rock meshes, for example contact stamps, vines and cave builds.
        private readonly HashSet<MeshRenderer> _toolRenderers = new();
        private VgScene _scene;
        private Material _material;
        private ShadowCastingMode _shadowCasting;
        private bool _checked;
        private bool _toolMeshesRead;
        private string _cachePath;
        private Hash128? _cacheKey;
#if UNITY_EDITOR
        private RockFaceVirtualBuild _build;
#endif

        private sealed class Chunk
        {
            public GameObject Object;
            // Null after the move to virtual geometry.
            public Mesh[] Levels;
            public bool Collider;
            public UnityEngine.Terrain Terrain;
            public Bounds Bounds;
            public int Instance = -1;
            public Material InstanceMaterial;
            public bool MeshPath;
            // True when the chunk has noise cut-aways or a cave entrance: its virtual geometry material is masked.
            public bool Masked;
            // The vertex count, bounds and LOD transition of each level, kept after the move.
            public (int VertexCount, Bounds Bounds)[] Shapes;
            public float[] Transitions;
        }

        /// <summary>True when chunks draw as virtual geometry.</summary>
        public bool Active { get; private set; }

        /// <summary>
        /// True when the chunks draw as virtual geometry or wait for it. A script reload cannot hand over such an output.
        /// </summary>
        public bool ActiveOrBuilding
        {
            get
            {
#if UNITY_EDITOR
                if (_build != null) return true;
#endif
                return Active;
            }
        }

        /// <summary>
        /// Adds a chunk in the order of the cache file. Its meshes keep their CPU copies when
        /// <see cref="RockFaceChunks.KeepCpuCopies"/> was on at their creation.
        /// </summary>
        public void Add(GameObject chunkObject, Mesh[] levels, bool collider, UnityEngine.Terrain terrain, Bounds bounds,
            Material material, ShadowCastingMode shadowCasting)
        {
            _material = material;
            _shadowCasting = shadowCasting;
            _chunks.Add(new Chunk
            {
                Object = chunkObject, Levels = levels, Collider = collider, Terrain = terrain, Bounds = bounds
            });
        }

        /// <summary>
        /// Moves the chunks to virtual geometry when <see cref="LoogaGeneratedVirtualGeometry.Enabled"/> is on and the
        /// rock material has a virtual geometry resolve pass. Only the first call after the chunks were added acts. The
        /// data comes from the ".vg" file of the cache file, or this builds it. Edit mode builds it on a worker thread and
        /// writes the file. The chunks draw as meshes until then.
        /// </summary>
        /// <param name="cachePath">The cache file of the meshes, or null for an output without one.</param>
        /// <param name="key">The key of the cache file, or null in a player (the file of the build).</param>
        /// <param name="coverDraws">True when the owner draws the terrain cover (submesh 1) of its chunks.</param>
        /// <param name="meshes">The meshes that the owner destroys at its release. This changes the list.</param>
        /// <param name="meta">The meta text of the cache file, when there is a key.</param>
        /// <param name="moved">Called after chunks moved to virtual geometry, now or later.</param>
        public void Apply(string cachePath, Hash128? key, string meta, bool coverDraws, List<Mesh> meshes, Action moved)
        {
            if (_checked) return;
            _checked = true;
            if (!LoogaGeneratedVirtualGeometry.Enabled || _chunks.Count == 0) return;

            List<Bounds> entrances = LoogaCaveEntrance.DetailAreas();
            if (!VgScene.Default.IsSupported || !RockFaceVirtualGeometry.CanDraw(_material))
            {
                FreeCpuCopies(entrances);
                return;
            }

            Hash128? fileKey = key.HasValue ? RockFaceVirtualGeometry.FileKey(key.Value, meta) : null;
            RockFaceVirtualGeometry.Entry[] entries = cachePath != null
                ? RockFaceVirtualGeometry.Read(cachePath, fileKey, _chunks.Count)
                : null;
            // Without a file, the chunks stay meshes where virtual geometry cannot build (not Windows x64).
            if (entries == null && !RockFaceVirtualGeometry.CanBuild)
            {
                FreeCpuCopies(entrances);
                return;
            }
#if UNITY_EDITOR
            if (entries == null && !Application.isPlaying)
            {
                _build = RockFaceVirtualBuild.Add(FinestMeshes(), built =>
                {
                    _build = null;
                    if (built == null)
                    {
                        FreeCpuCopies(LoogaCaveEntrance.DetailAreas());
                        return;
                    }
                    if (cachePath != null && fileKey.HasValue)
                    {
                        RockFaceVirtualGeometry.Write(cachePath, fileKey.Value, built);
                    }
                    Move(built, cachePath, key, coverDraws, meshes, moved);
                });
                return;
            }
#endif
            entries ??= Array.ConvertAll(FinestMeshes(), RockFaceVirtualGeometry.Build);
            Move(entries, cachePath, key, coverDraws, meshes, moved);
        }

        private Mesh[] FinestMeshes()
        {
            var meshes = new Mesh[_chunks.Count];
            for (int index = 0; index < meshes.Length; index++)
            {
                meshes[index] = _chunks[index].Levels[0];
            }
            return meshes;
        }

        private void Move(RockFaceVirtualGeometry.Entry[] entries, string cachePath, Hash128? key, bool coverDraws,
            List<Mesh> meshes, Action moved)
        {
            List<Bounds> entrances = LoogaCaveEntrance.DetailAreas();
            _scene = VgScene.Default;
            _cachePath = cachePath;
            _cacheKey = key;
            bool alongLight = RockFaceVirtualGeometry.ShadowBiasAlongLight(_material);
            bool masks = _material.FindPass(VgScene.MaskedVisibilityPassName) >= 0;
            var removed = new HashSet<Mesh>();
            for (int index = 0; index < entries.Length; index++)
            {
                Chunk chunk = _chunks[index];
                // Chunks with noise cut-aways or in a cave entrance area clip pixels (RockClipShow): they need the masked
                // passes of the shader. The cave tools read the finest level near an entrance (ReadToolMeshes), so
                // without a cache file such a chunk stays a mesh.
                bool nearEntrance = RockFaceChunks.InAreas(chunk.Bounds, entrances);
                bool clips = entries[index].CutAway || nearEntrance;
                if (clips && !masks || nearEntrance && cachePath == null)
                {
                    FreeCpuCopies(chunk, entrances);
                    chunk.MeshPath = true;
                    LoogaGeneratedVirtualGeometry.MeshPathChunkCount++;
                    continue;
                }
                chunk.Masked = clips;
                Move(chunk, entries[index].Data, alongLight, coverDraws, meshes, removed);
            }
            meshes.RemoveAll(removed.Contains);
            if (Active) moved();
        }

        private void Move(Chunk chunk, VgMeshData data, bool alongLight, bool coverDraws, List<Mesh> meshes,
            HashSet<Mesh> removed)
        {
            var group = chunk.Object.GetComponent<LODGroup>();
            LOD[] lods = group.GetLODs();
            var rock = (MeshRenderer)lods[0].renderers[0];
            chunk.Shapes = new (int, Bounds)[chunk.Levels.Length];
            chunk.Transitions = new float[lods.Length];
            for (int level = 0; level < chunk.Levels.Length; level++)
            {
                chunk.Shapes[level] = (chunk.Levels[level].vertexCount, chunk.Levels[level].bounds);
            }
            for (int level = 0; level < lods.Length; level++)
            {
                chunk.Transitions[level] = lods[level].screenRelativeTransitionHeight;
            }
            chunk.InstanceMaterial = RockFaceVirtualGeometry.AcquireMaterial(_material, chunk.Terrain, chunk.Masked);
            chunk.Instance = _scene.Add(new VgInstance
            {
                Mesh = data,
                LocalToWorld = chunk.Object.transform.localToWorldMatrix,
                Materials = new[] { chunk.InstanceMaterial },
                CastShadows = _shadowCasting != ShadowCastingMode.Off,
                ShadowBiasAlongLight = alongLight,
                Layer = chunk.Object.layer,
                RenderingLayerMask = rock.renderingLayerMask
            });
            Active = true;
            LoogaGeneratedVirtualGeometry.InstanceCount++;

            // The terrain cover stays on mesh renderers: a cover-only mesh for each level.
            Material cover = coverDraws && chunk.Terrain ? LoogaTerrainGroundBlock.SurfaceMeshMaterial(chunk.Terrain) : null;
            bool covered = false;
            for (int level = 0; level < lods.Length; level++)
            {
                var renderer = (MeshRenderer)lods[level].renderers[0];
                Mesh coverMesh = coverDraws ? RockFaceChunks.CoverMesh(chunk.Levels[level]) : null;
                if (!coverMesh)
                {
                    Destroy(renderer.gameObject);
                    lods[level].renderers = Array.Empty<Renderer>();
                    continue;
                }
                covered = true;
                meshes.Add(coverMesh);
                renderer.GetComponent<MeshFilter>().sharedMesh = coverMesh;
                if (cover) renderer.sharedMaterial = cover;
                renderer.enabled = cover;
                _coverRenderers.Add(renderer);
            }
            if (covered)
            {
                group.SetLODs(lods);
                group.RecalculateBounds();
            }
            else
            {
                Destroy(group);
            }
            if (chunk.Collider && chunk.Object.TryGetComponent(out MeshCollider collider))
            {
                Mesh colliderMesh = RockFaceChunks.ColliderMesh(chunk.Levels[1]);
                meshes.Add(colliderMesh);
                collider.sharedMesh = colliderMesh;
            }
            foreach (Mesh mesh in chunk.Levels)
            {
                removed.Add(mesh);
                Destroy(mesh);
            }
            chunk.Levels = null;
        }

        /// <summary>True for a renderer that draws only the terrain cover of a virtual geometry chunk.</summary>
        public bool IsCover(MeshRenderer renderer)
        {
            return _coverRenderers.Contains(renderer);
        }

        /// <summary>True for a renderer that does not draw, of the hidden LOD group of a virtual geometry chunk.</summary>
        public bool IsTool(MeshRenderer renderer)
        {
            return _toolRenderers.Contains(renderer);
        }

        /// <summary>
        /// Gives each virtual geometry chunk a hidden LOD group with renderers that do not draw, for tools that read the
        /// rock meshes. The first call reads the meshes from the cache file. The cache file gives them the CPU copies
        /// of the mesh path (the collider level, and the finest level near cave entrances).
        /// </summary>
        /// <param name="meshes">The meshes that the owner destroys at its release. This adds the level meshes.</param>
        public void ReadToolMeshes(List<Mesh> meshes)
        {
            if (!Active || _toolMeshesRead) return;
            _toolMeshesRead = true;
            if (_cachePath == null) return;
#if UNITY_EDITOR
            GeneratedMeshCache.WaitForWrites();
#endif
            ReadToolMeshesFromCache(meshes);
        }

        /// <summary>
        /// Adds the vertex count and the bounds of the level meshes of the virtual geometry chunks, without a read of
        /// the meshes, for checks that see whether the rock changed.
        /// </summary>
        public void AddMeshShapes(int level, List<(int VertexCount, Bounds Bounds)> result)
        {
            foreach (Chunk chunk in _chunks)
            {
                if (chunk.Shapes != null && level >= 0 && level < chunk.Shapes.Length) result.Add(chunk.Shapes[level]);
            }
        }

        private void ReadToolMeshesFromCache(List<Mesh> meshes)
        {
            if (!GeneratedMeshCache.TryRead(_cachePath, _cacheKey, GeneratedMeshCache.Terrains(),
                    LoogaCaveEntrance.DetailAreas(), out _, out List<(RockFaceChunks.Chunk Chunk, bool Collider)> chunks))
            {
                return;
            }
            for (int index = 0; index < chunks.Count; index++)
            {
                Mesh[] levels = chunks[index].Chunk.Levels;
                Chunk chunk = index < _chunks.Count ? _chunks[index] : null;
                if (chunk == null || chunk.Instance < 0 || !chunk.Object || levels.Length != chunk.Transitions.Length)
                {
                    foreach (Mesh mesh in levels)
                    {
                        Destroy(mesh);
                    }
                    continue;
                }
                var toolObject = new GameObject("Tool")
                {
                    hideFlags = HideFlags.HideAndDontSave, layer = chunk.Object.layer
                };
                toolObject.transform.SetParent(chunk.Object.transform, false);
                var lods = new LOD[levels.Length];
                for (int level = 0; level < levels.Length; level++)
                {
                    var levelObject = new GameObject("Tool LOD" + level)
                    {
                        hideFlags = HideFlags.HideAndDontSave, layer = chunk.Object.layer
                    };
                    levelObject.transform.SetParent(toolObject.transform, false);
                    levelObject.AddComponent<MeshFilter>().sharedMesh = levels[level];
                    var renderer = levelObject.AddComponent<MeshRenderer>();
                    renderer.sharedMaterial = _material;
                    renderer.shadowCastingMode = ShadowCastingMode.Off;
                    renderer.forceRenderingOff = true;
                    meshes.Add(levels[level]);
                    _toolRenderers.Add(renderer);
                    lods[level] = new LOD(chunk.Transitions[level], new Renderer[] { renderer });
                }
                toolObject.AddComponent<LODGroup>().SetLODs(lods);
            }
        }

        /// <summary>Gives the virtual geometry chunks another rock material.</summary>
        public void SetMaterial(Material material)
        {
            _material = material;
            foreach (MeshRenderer renderer in _toolRenderers)
            {
                if (renderer) renderer.sharedMaterial = material;
            }
            foreach (Chunk chunk in _chunks)
            {
                if (chunk.Instance < 0) continue;

                Material previous = chunk.InstanceMaterial;
                chunk.InstanceMaterial = RockFaceVirtualGeometry.AcquireMaterial(material, chunk.Terrain, chunk.Masked);
                _scene.SetMaterials(chunk.Instance, new[] { chunk.InstanceMaterial });
                RockFaceVirtualGeometry.ReleaseMaterial(previous);
            }
        }

        /// <summary>Removes the instances and forgets the chunks. The owner destroys the objects and meshes.</summary>
        public void Release()
        {
#if UNITY_EDITOR
            _build?.Cancel();
            _build = null;
#endif
            foreach (Chunk chunk in _chunks)
            {
                if (chunk.MeshPath) LoogaGeneratedVirtualGeometry.MeshPathChunkCount--;
                if (chunk.Instance < 0) continue;

                _scene.Remove(chunk.Instance);
                RockFaceVirtualGeometry.ReleaseMaterial(chunk.InstanceMaterial);
                LoogaGeneratedVirtualGeometry.InstanceCount--;
            }
            _chunks.Clear();
            _coverRenderers.Clear();
            _toolRenderers.Clear();
            Active = false;
            _checked = false;
            _toolMeshesRead = false;
            _scene = null;
            _cachePath = null;
            _cacheKey = null;
        }

        /// <summary>
        /// True when a chunk in the cave entrance areas is not as an entrance needs it: it draws as opaque virtual
        /// geometry (without the entrance clip), or it is a mesh whose finest level has no CPU copy (the cave tools read
        /// it). This happens when the owner loaded before the entrance enabled. The owner then loads again.
        /// </summary>
        public bool MissesEntrances(IReadOnlyList<Bounds> areas)
        {
            foreach (Chunk chunk in _chunks)
            {
                if (chunk.Instance >= 0 && !chunk.Masked && RockFaceChunks.InAreas(chunk.Bounds, areas)) return true;
                if (chunk.Levels != null && chunk.Levels[0] && !chunk.Levels[0].isReadable &&
                    RockFaceChunks.InAreas(chunk.Levels[0].bounds, areas))
                {
                    return true;
                }
            }
            return false;
        }

        private void FreeCpuCopies(IReadOnlyList<Bounds> entrances)
        {
            foreach (Chunk chunk in _chunks)
            {
                FreeCpuCopies(chunk, entrances);
            }
        }

        // A chunk that stays on the mesh path frees the CPU copies that the build kept for virtual geometry.
        private static void FreeCpuCopies(Chunk chunk, IReadOnlyList<Bounds> entrances)
        {
            if (chunk.Levels == null) return;

            for (int level = 0; level < chunk.Levels.Length; level++)
            {
                RockFaceChunks.FreeCpuCopy(chunk.Levels[level], chunk.Collider && level == 1, level == 0 ? entrances : null);
            }
        }

        private static void Destroy(UnityEngine.Object target)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(target);
            else UnityEngine.Object.DestroyImmediate(target);
        }
    }
}
