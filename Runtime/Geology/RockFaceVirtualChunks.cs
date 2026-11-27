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
    // of level 1) and, when its cover draws, renderers for the terrain cover only. A chunk with noise cut-aways or near
    // a cave entrance stays on the mesh path, because the virtual geometry raster has no clip.
    internal sealed class RockFaceVirtualChunks
    {
        // The margin around a cave entrance where the chunks stay on the mesh path (the entrance clip), in meters.
        private const float EntranceMargin = 4f;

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
            // True when the chunk has noise cut-aways: its virtual geometry material is masked.
            public bool Masked;
            // The vertex count, bounds and LOD transition of each level, kept after the move.
            public (int VertexCount, Bounds Bounds)[] Shapes;
            public float[] Transitions;
        }

        /// <summary>True when chunks draw as virtual geometry.</summary>
        public bool Active { get; private set; }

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
        /// data comes from the ".vg" file of the cache file, or this builds it (the editor then writes the file).
        /// </summary>
        /// <param name="cachePath">The cache file of the meshes, or null for an output without one.</param>
        /// <param name="key">The key of the cache file, or null in a player (the file of the build).</param>
        /// <param name="coverDraws">True when the owner draws the terrain cover (submesh 1) of its chunks.</param>
        /// <param name="meshes">The meshes that the owner destroys at its release. This changes the list.</param>
        public void Apply(string cachePath, Hash128? key, bool coverDraws, List<Mesh> meshes)
        {
            if (_checked) return;
            _checked = true;
            if (!LoogaGeneratedVirtualGeometry.Enabled || _chunks.Count == 0) return;

            List<Bounds> entrances = LoogaCaveEntrance.DetailAreas();
            VgScene scene = VgScene.Default;
            if (!scene.IsSupported || !RockFaceVirtualGeometry.CanDraw(_material))
            {
                foreach (Chunk chunk in _chunks)
                {
                    FreeCpuCopies(chunk, entrances);
                }
                return;
            }

            RockFaceVirtualGeometry.Entry[] entries = cachePath != null
                ? RockFaceVirtualGeometry.Read(cachePath, key, _chunks.Count)
                : null;
            // Without a file, the chunks stay meshes where virtual geometry cannot build (not Windows x64).
            if (entries == null && !RockFaceVirtualGeometry.CanBuild)
            {
                foreach (Chunk chunk in _chunks)
                {
                    FreeCpuCopies(chunk, entrances);
                }
                return;
            }
            if (entries == null)
            {
                entries = new RockFaceVirtualGeometry.Entry[_chunks.Count];
                for (int index = 0; index < entries.Length; index++)
                {
                    entries[index] = RockFaceVirtualGeometry.Build(_chunks[index].Levels[0]);
                }
#if UNITY_EDITOR
                if (cachePath != null && key.HasValue && !Application.isPlaying)
                {
                    RockFaceVirtualGeometry.Write(cachePath, key.Value, entries);
                }
#endif
            }
            _scene = scene;
            _cachePath = cachePath;
            _cacheKey = key;
            bool alongLight = RockFaceVirtualGeometry.ShadowBiasAlongLight(_material);
            bool masks = _material.FindPass(VgScene.MaskedVisibilityPassName) >= 0;
            var removed = new HashSet<Mesh>();
            for (int index = 0; index < entries.Length; index++)
            {
                Chunk chunk = _chunks[index];
                Bounds near = chunk.Bounds;
                near.Expand(2f * EntranceMargin);
                // Chunks near a cave entrance stay meshes: the cave tools read their finest level. Chunks with cut-aways
                // stay meshes when the shader has no masked passes.
                bool cutAway = entries[index].CutAway;
                if (Intersects(near, entrances) || cutAway && !masks)
                {
                    FreeCpuCopies(chunk, entrances);
                    chunk.MeshPath = true;
                    LoogaGeneratedVirtualGeometry.MeshPathChunkCount++;
                    continue;
                }
                // Chunks with noise cut-aways draw with a masked material copy (the clip of RockClipShow).
                chunk.Masked = cutAway;
                Move(chunk, entries[index].Data, alongLight, coverDraws, meshes, removed);
            }
            meshes.RemoveAll(removed.Contains);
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
        /// True when a chunk near the cave entrance areas is not as an entrance needs it: it draws as virtual geometry
        /// (the raster has no entrance clip), or its finest level has no CPU copy (the cave tools read it). This happens
        /// when the owner loaded before the entrance enabled. The owner then loads again.
        /// </summary>
        public bool MissesEntrances(IReadOnlyList<Bounds> areas)
        {
            foreach (Chunk chunk in _chunks)
            {
                Bounds near = chunk.Bounds;
                near.Expand(2f * EntranceMargin);
                if (chunk.Instance >= 0 && Intersects(near, areas)) return true;
                if (chunk.Levels != null && chunk.Levels[0] && !chunk.Levels[0].isReadable &&
                    RockFaceChunks.InAreas(chunk.Levels[0].bounds, areas))
                {
                    return true;
                }
            }
            return false;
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

        private static bool Intersects(Bounds bounds, IReadOnlyList<Bounds> areas)
        {
            foreach (Bounds area in areas)
            {
                if (area.Intersects(bounds)) return true;
            }
            return false;
        }

        private static void Destroy(UnityEngine.Object target)
        {
            if (Application.isPlaying) UnityEngine.Object.Destroy(target);
            else UnityEngine.Object.DestroyImmediate(target);
        }
    }
}
