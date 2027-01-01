using System;
using System.Collections.Generic;
using System.IO;
using LoogaSoft.Terrain.Surface;
using LoogaSoft.VirtualGeometry;
using UnityEngine;

namespace LoogaSoft.Terrain.Geology
{
    // Virtual geometry of the rock chunks (LoogaGeneratedVirtualGeometry): the build settings, the ".vg" file next to the
    // mesh cache file of a generator, and the rock materials with the ground values of each terrain.
    internal static class RockFaceVirtualGeometry
    {
        // The layout of the ".vg" file. Change it when the build settings, the entry layout or the builder output
        // change (2: hierarchies up to one root, 3: meshoptimizer simplifies the groups).
        private const int FileVersion = 3;

        private static readonly int RockMasksId = Shader.PropertyToID("_RockMasks");
        private static readonly int GroundControlPackedId = Shader.PropertyToID("_GroundControlPacked");
        private const string RockUvKeyword = "_ROCK_UV";

        // One copy of a rock material for each terrain. A virtual geometry instance has no property block, so its
        // material holds the ground values of the terrain below it. The outputs share the copies: the virtual geometry
        // scene has a limit of material bins.
        private sealed class Variant
        {
            public Material Source;
            public UnityEngine.Terrain Terrain;
            public bool Masked;
            public Material Material;
            // The ground values as a block too, so a check can find control maps that the terrain destroyed, and so the
            // compute shading of virtual geometry can bind them (VgMaterialValues): the material does not give them back.
            public MaterialPropertyBlock Ground;
            public int References;
            public int SourceCrc;
        }

        private static readonly Dictionary<(Material, UnityEngine.Terrain, bool), Variant> Variants = new();
        private static readonly int MaskedId = Shader.PropertyToID(VgScene.MaskedPropertyName);
        private static readonly Dictionary<Material, Variant> VariantsByMaterial = new();

        /// <summary>One chunk of a ".vg" file: the virtual geometry of the rock and the cut-away flag of its mesh.</summary>
        public struct Entry
        {
            public VgMeshData Data;
            public bool CutAway;
        }

        /// <summary>
        /// Normals in 12 bits and the ground offset (UV1) in fixed 1/1024 steps. The other values are the defaults.
        /// </summary>
        public static VgMeshSettings Settings
        {
            get
            {
                VgMeshSettings settings = VgMeshSettings.Default;
                settings.NormalBits = 12;
                settings.Uv1Encoding = VgAttributeEncoding.Fixed;
                settings.Uv1Step = 1f / 1024f;
                return settings;
            }
        }

        /// <summary>True when this editor or player can build virtual geometry (Windows x64).</summary>
        public static bool CanBuild => ClusterDagBuilder.IsSupported;

        /// <summary>Why virtual geometry cannot build here.</summary>
        public static string CannotBuildMessage => ClusterDagBuilder.UnsupportedMessage;

        public static string FilePath(string cachePath)
        {
            return cachePath + ".vg";
        }

        /// <summary>
        /// The key of the ".vg" file of a cache file. It includes the meta text, because that text can hold the ground of the
        /// meshes while the key of the cache file does not.
        /// </summary>
        public static Hash128 FileKey(Hash128 key, string meta)
        {
            key.Append(meta);
            return key;
        }

        /// <summary>True when the material has the resolve pass of virtual geometry.</summary>
        public static bool CanDraw(Material material)
        {
            return material && material.shader && VgMaterials.HasResolve(material);
        }

        /// <summary>True when the shadow bias of the material goes along the light only (rock with surface masks).</summary>
        public static bool ShadowBiasAlongLight(Material material)
        {
            return material.HasFloat(RockMasksId) && material.GetFloat(RockMasksId) > 0.5f;
        }

        /// <summary>Builds the entry of a readable chunk mesh. Submesh 0 (the rock) becomes the virtual geometry.</summary>
        public static Entry Build(Mesh rock)
        {
            return Build(VgMeshSource.FromMesh(rock, 0), RockFaceChunks.HasCutAway(rock));
        }

        /// <summary>Builds the entry of the rock of a chunk. Any thread.</summary>
        public static Entry Build(VgMeshSource rock, bool cutAway)
        {
            return new Entry { Data = VgMeshBuilder.Build(rock, Settings), CutAway = cutAway };
        }

        /// <summary>
        /// Reads the ".vg" file of a cache file. Returns null when there is no file, or when it does not belong to the
        /// cache file: another key, another chunk count or another format.
        /// </summary>
        /// <param name="key">The <see cref="FileKey"/>, or null to take it from the cache file (a player).</param>
        public static Entry[] Read(string cachePath, Hash128? key, int chunkCount)
        {
            if (!key.HasValue)
            {
                if (!GeneratedMeshCache.ReadHeader(cachePath, out string stored, out string meta, out _)) return null;
                key = FileKey(Hash128.Parse(stored), meta);
            }
            try
            {
                using BinaryReader reader = GeneratedMeshCache.OpenFile(FilePath(cachePath), key.Value);
                if (reader == null || reader.ReadInt32() != FileVersion || reader.ReadInt32() != VgMeshData.FormatVersion ||
                    reader.ReadInt32() != chunkCount)
                {
                    return null;
                }
                var entries = new Entry[chunkCount];
                for (int index = 0; index < chunkCount; index++)
                {
                    entries[index].CutAway = reader.ReadBoolean();
                    entries[index].Data = VgMeshSerializer.Read(reader);
                }
                return entries;
            }
            catch (Exception exception) when (exception is IOException || exception is InvalidDataException)
            {
                return null;
            }
        }

#if UNITY_EDITOR
        /// <summary>Writes the ".vg" file of a cache file on a worker thread. The key is the <see cref="FileKey"/>.</summary>
        public static void Write(string cachePath, Hash128 key, Entry[] entries)
        {
            GeneratedMeshCache.WriteFile(FilePath(cachePath), key, writer =>
            {
                writer.Write(FileVersion);
                writer.Write(VgMeshData.FormatVersion);
                writer.Write(entries.Length);
                foreach (Entry entry in entries)
                {
                    writer.Write(entry.CutAway);
                    VgMeshSerializer.Write(writer, entry.Data);
                }
            });
        }

        /// <summary>
        /// Makes the ".vg" file of a rock cache file when it has no current one, for a player build. Returns false when
        /// the cache file cannot be read. Main thread.
        /// </summary>
        public static bool EnsureFile(string cachePath)
        {
            if (!CanBuild) return false;
            if (!GeneratedMeshCache.ReadHeader(cachePath, out string stored, out string meta, out int chunkCount)) return false;
            Hash128 key = Hash128.Parse(stored);
            Hash128 fileKey = FileKey(key, meta);
            if (Read(cachePath, fileKey, chunkCount) != null) return true;

            List<(RockFaceChunks.Chunk Chunk, bool Collider)> chunks;
            RockFaceChunks.KeepCpuCopies = true;
            try
            {
                if (!GeneratedMeshCache.TryRead(cachePath, key, GeneratedMeshCache.Terrains(), null, out _, out chunks))
                {
                    return false;
                }
            }
            finally
            {
                RockFaceChunks.KeepCpuCopies = false;
            }
            var entries = new Entry[chunks.Count];
            try
            {
                for (int index = 0; index < chunks.Count; index++)
                {
                    entries[index] = Build(chunks[index].Chunk.Levels[0]);
                }
            }
            finally
            {
                foreach ((RockFaceChunks.Chunk chunk, bool _) in chunks)
                {
                    foreach (Mesh mesh in chunk.Levels)
                    {
                        UnityEngine.Object.DestroyImmediate(mesh);
                    }
                }
            }
            Write(cachePath, fileKey, entries);
            return true;
        }
#endif

        /// <summary>
        /// The material of the virtual geometry of a chunk: the rock material, or a copy with the ground values of the
        /// terrain below the chunk. A chunk with cut-aways (<paramref name="masked"/>) gets a copy that virtual geometry
        /// clips (<see cref="VgScene.IsMasked"/>); the other chunks get an opaque material. Give it back with
        /// <see cref="ReleaseMaterial"/>.
        /// </summary>
        public static Material AcquireMaterial(Material source, UnityEngine.Terrain terrain, bool masked = false)
        {
            if (!terrain && masked == VgScene.IsMasked(source)) return source;

            if (Variants.TryGetValue((source, terrain, masked), out Variant variant))
            {
                variant.References++;
                return variant.Material;
            }
            if (Variants.Count == 0)
            {
                LoogaTerrainSurfaceBinding.SurfaceChanged += OnSurfaceChanged;
#if UNITY_EDITOR
                UnityEditor.EditorApplication.update += EditorTick;
#endif
            }
            variant = new Variant
            {
                Source = source,
                Terrain = terrain,
                Masked = masked,
                References = 1,
                Material = new Material(source)
                {
                    name = source.name + " (" + (terrain ? terrain.name : "no terrain") + (masked ? ", masked)" : ")"),
                    hideFlags = HideFlags.HideAndDontSave
                }
            };
#if UNITY_EDITOR
            variant.SourceCrc = source.ComputeCRC();
#endif
            ApplyGround(variant);
            Variants.Add((source, terrain, masked), variant);
            VariantsByMaterial.Add(variant.Material, variant);
            return variant.Material;
        }

        public static void ReleaseMaterial(Material material)
        {
            if (ReferenceEquals(material, null) || !VariantsByMaterial.TryGetValue(material, out Variant variant)) return;

            variant.References--;
            if (variant.References > 0) return;

            Variants.Remove((variant.Source, variant.Terrain, variant.Masked));
            VariantsByMaterial.Remove(material);
            VgMaterialValues.Remove(material);
            if (Application.isPlaying) UnityEngine.Object.Destroy(material);
            else UnityEngine.Object.DestroyImmediate(material);
            if (Variants.Count > 0) return;

            LoogaTerrainSurfaceBinding.SurfaceChanged -= OnSurfaceChanged;
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= EditorTick;
#endif
        }

        // The masked state, then the ground values of the terrain (a copy without a terrain has none).
        private static void ApplyGround(Variant variant)
        {
            variant.Material.SetFloat(MaskedId, variant.Masked ? 1f : 0f);
            if (!variant.Terrain) return;

            LoogaTerrainGroundBlock.Apply(variant.Material, variant.Terrain);
            variant.Ground = LoogaTerrainGroundBlock.Create(variant.Terrain);
            // The compute form reads only packed control maps, and the ground with asset UVs binds more than the 64
            // resources of a compute shader (LoogaRockFaceVgShade.compute). Such a copy draws its pixel pass.
            if (variant.Ground.GetVector(GroundControlPackedId).x > 0f && !variant.Material.IsKeywordEnabled(RockUvKeyword))
            {
                VgMaterialValues.Set(variant.Material, variant.Ground);
            }
            else
            {
                VgMaterialValues.RequirePixelPass(variant.Material, variant.Material.IsKeywordEnabled(RockUvKeyword)
                    ? $"the terrain ground and {RockUvKeyword} together bind too many textures for a compute shader"
                    : $"the control maps of the terrain '{variant.Terrain.name}' are not packed");
            }
        }

        private static void OnSurfaceChanged(UnityEngine.Terrain terrain)
        {
            foreach (Variant variant in VariantsByMaterial.Values)
            {
                if (variant.Terrain == terrain) ApplyGround(variant);
            }
        }

#if UNITY_EDITOR
        // A change of a rock material reaches its copies, and a copy whose control maps the terrain destroyed (for
        // example in a scene save) reads the ground again.
        private static void EditorTick()
        {
            foreach (Variant variant in VariantsByMaterial.Values)
            {
                if (!variant.Source || !variant.Terrain || !variant.Material) continue;

                int crc = variant.Source.ComputeCRC();
                if (crc != variant.SourceCrc)
                {
                    variant.SourceCrc = crc;
                    variant.Material.shader = variant.Source.shader;
                    variant.Material.CopyPropertiesFromMaterial(variant.Source);
                    variant.Material.enabledKeywords = variant.Source.enabledKeywords;
                    ApplyGround(variant);
                }
                else if (!LoogaTerrainGroundBlock.HasControlMaps(variant.Ground))
                {
                    ApplyGround(variant);
                }
            }
        }
#endif
    }
}
