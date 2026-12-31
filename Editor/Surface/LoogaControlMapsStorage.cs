using System;
using System.Collections.Generic;
using System.Linq;
using Unity.Collections;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Surface.Editor
{
    /// <summary>
    /// Editor storage of packed control maps (<see cref="LoogaControlMaps"/>): copies the live packed maps of a terrain
    /// surface binding into its asset, and converts terrains between alphamap storage and packed storage.
    /// </summary>
    /// <remarks>
    /// Packed storage: the terrain keeps its texture layers in a <c>&lt;terrain data&gt; Controls.asset</c> next to its
    /// terrain data, as two RGBA8 maps with mips (not readable, so no CPU copy), and its terrain data gets 16 x 16
    /// alphamaps. The conversion keeps the packed maps byte for byte: it stores the maps that the binding packed from the
    /// alphamaps. The reverse writes the 4 layers of each texel back into alphamaps of the stored size.
    /// A store compares the hash of the map data with the hash in the asset. Maps that the asset holds already are not
    /// stored again, so the asset stays unchanged and the next save does not write and import it.
    /// </remarks>
    [InitializeOnLoad]
    internal static class LoogaControlMapsStorage
    {
        // The smallest alphamap size of a terrain data.
        private const int SmallAlphamapResolution = 16;
        // Rows of alphamaps that the reverse writes at once (2048 x 256 x 32 layers of floats: 64 MB).
        private const int RestoreRows = 256;

        static LoogaControlMapsStorage()
        {
            LoogaTerrainSurfaceBinding.StoreControls = Store;
        }

        // Copies the live packed maps into the asset of the binding when they differ from the stored maps.
        private static bool Store(LoogaTerrainSurfaceBinding binding, bool writeFile)
        {
            LoogaControlMaps maps = binding.ControlMaps;
            LoogaPackedControls packed = binding.PackedControls;
            if (!maps || packed == null || !packed.IsValid || !EditorUtility.IsPersistent(maps)) return false;

            StoreMaps(maps, packed);
            if (writeFile)
            {
                AssetDatabase.SaveAssetIfDirty(maps);
                Unload(maps);
            }
            return true;
        }

        // Reads the packed maps from the GPU. When their data differs from the stored data, the maps replace the stored
        // maps and the asset is marked changed. Returns true when the asset changed.
        // A stamp world writes the packed maps of all terrains after most loads. Without the hash check, each save wrote
        // and imported all control map assets again (Kubera World: 49 files).
        private static bool StoreMaps(LoogaControlMaps maps, LoogaPackedControls packed)
        {
            NativeArray<byte>[] index = null;
            NativeArray<byte>[] weight = null;
            try
            {
                index = ReadMips(packed.Index, maps.name + " Index");
                weight = ReadMips(packed.Weight, maps.name + " Weight");
                Hash128 hash = HashOf(packed.Index, index, weight);
                if (maps.IsValid && maps.ContentHash == hash) return false;

                ReplaceMaps(maps, CreateTexture(packed.Index, index, maps.name + " Index"),
                    CreateTexture(packed.Weight, weight, maps.name + " Weight"), hash);
                return true;
            }
            finally
            {
                Dispose(index);
                Dispose(weight);
            }
        }

        // Reads all mips of a packed map from the GPU as RGBA8 data. The caller disposes the arrays.
        private static NativeArray<byte>[] ReadMips(Texture source, string name)
        {
            var mips = new NativeArray<byte>[source.mipmapCount];
            for (int mip = 0; mip < mips.Length; mip++)
            {
                AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(source, mip, TextureFormat.RGBA32);
                request.WaitForCompletion();
                if (request.hasError)
                {
                    Dispose(mips);
                    throw new InvalidOperationException("The GPU readback of " + name + " failed.");
                }
                mips[mip] = new NativeArray<byte>(request.GetData<byte>(), Allocator.Persistent);
            }
            return mips;
        }

        // The hash of the size and the data of both maps.
        private static Hash128 HashOf(Texture source, NativeArray<byte>[] index, NativeArray<byte>[] weight)
        {
            Hash128 hash = Hash128.Compute(source.width);
            hash.Append(source.height);
            foreach (NativeArray<byte> mip in index)
            {
                hash.Append(mip);
            }
            foreach (NativeArray<byte> mip in weight)
            {
                hash.Append(mip);
            }
            return hash;
        }

        private static void Dispose(NativeArray<byte>[] mips)
        {
            if (mips == null) return;
            foreach (NativeArray<byte> mip in mips)
            {
                if (mip.IsCreated) mip.Dispose();
            }
        }

        /// <summary>
        /// Makes a texture that an asset can store from the mips of a packed map: RGBA8, point filter, clamp, not
        /// readable once saved (the player and the next editor load keep no CPU copy).
        /// </summary>
        private static Texture2D CreateTexture(Texture source, NativeArray<byte>[] mips, string name)
        {
            var texture = new Texture2D(source.width, source.height, GraphicsFormat.R8G8B8A8_UNorm, mips.Length,
                mips.Length > 1 ? TextureCreationFlags.MipChain : TextureCreationFlags.None)
            {
                name = name,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0
            };
            for (int mip = 0; mip < mips.Length; mip++)
            {
                texture.SetPixelData(mips[mip], mip);
            }
            texture.Apply(false, false);
            var serialized = new SerializedObject(texture);
            serialized.FindProperty("m_IsReadable").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return texture;
        }

        // Removes all textures of the asset, then adds the new maps. Earlier stores left the replaced maps in the file
        // (Kubera World 2026-12-13: 32 to 44 textures in each asset, in place of 2; cause not found). The removal finds
        // the textures by the asset path, so it also removes those old maps.
        private static void ReplaceMaps(LoogaControlMaps maps, Texture2D index, Texture2D weight, Hash128 hash)
        {
            string path = AssetDatabase.GetAssetPath(maps);
            var old = new HashSet<Object>();
            foreach (Object asset in AssetDatabase.LoadAllAssetRepresentationsAtPath(path))
            {
                if (asset is Texture2D) old.Add(asset);
            }
            foreach (Texture2D map in new[] { maps.Index, maps.Weight })
            {
                if (map && AssetDatabase.GetAssetPath(map) == path) old.Add(map);
            }
            foreach (Object asset in old)
            {
                AssetDatabase.RemoveObjectFromAsset(asset);
                Object.DestroyImmediate(asset, true);
            }
            AssetDatabase.AddObjectToAsset(index, maps);
            AssetDatabase.AddObjectToAsset(weight, maps);
            maps.SetMaps(index, weight, hash);
            EditorUtility.SetDirty(maps);
        }

        // After a save the maps in memory still hold their CPU data. The next read loads them from the file without it.
        private static void Unload(LoogaControlMaps maps)
        {
            if (maps.Index) Resources.UnloadAsset(maps.Index);
            if (maps.Weight) Resources.UnloadAsset(maps.Weight);
        }

        #region Conversion
        /// <summary>Stores the control maps of the selected terrains, or of all terrains, as packed maps.</summary>
        internal static void StorePacked()
        {
            int converted = 0;
            foreach (LoogaTerrainSurfaceBinding binding in Targets())
            {
                if (binding.StoresPackedControls) continue;
                string error = ConvertToPacked(binding);
                if (error == null) converted++;
                else Debug.LogWarning("[Looga Terrain] " + binding.Owner.name + ": " + error, binding.Owner);
            }
            Debug.Log("[Looga Terrain] Packed control map storage: " + converted + " terrains converted. Save the scene " +
                "to keep the change.");
        }

        /// <summary>Stores the control maps of the selected terrains, or of all terrains, in the terrain data.</summary>
        internal static void StoreInTerrainData()
        {
            int restored = 0;
            foreach (LoogaTerrainSurfaceBinding binding in Targets())
            {
                if (!binding.StoresPackedControls) continue;
                string error = ConvertToAlphamaps(binding);
                if (error == null) restored++;
                else Debug.LogWarning("[Looga Terrain] " + binding.Owner.name + ": " + error, binding.Owner);
            }
            Debug.Log("[Looga Terrain] Alphamap storage: " + restored + " terrains restored. The control map assets stay " +
                "on disk. Save the scene to keep the change.");
        }

        // The selected terrains, or all terrains of the open scenes when none is selected.
        private static List<LoogaTerrainSurfaceBinding> Targets()
        {
            var bindings = new List<LoogaTerrainSurfaceBinding>();
            foreach (GameObject selected in Selection.gameObjects)
            {
                if (LoogaTerrainTile.TryGet(selected.transform, out LoogaTerrainSurfaceBinding binding)) bindings.Add(binding);
            }
            if (bindings.Count == 0)
            {
                bindings.AddRange(LoogaTerrainTile.ActiveTiles.Select(tile => tile.Surface));
            }
            bindings.RemoveAll(binding => !binding.IsActive || !binding.Source);
            return bindings;
        }

        /// <summary>
        /// Moves the texture layers of a terrain into packed storage: stores the packed maps that the binding reads now
        /// in a new asset next to the terrain data, assigns it, and gives the terrain data 16 x 16 alphamaps. Returns
        /// null on success, else the reason.
        /// </summary>
        internal static string ConvertToPacked(LoogaTerrainSurfaceBinding binding)
        {
            UnityEngine.Terrain terrain = binding.Source;
            TerrainData data = terrain.terrainData;
            if (!data || !EditorUtility.IsPersistent(data)) return "the terrain data is not an asset";
            LoogaPackedControls packed = binding.PackedControls;
            if (packed == null || !packed.IsValid || packed.IsShipped) return "the binding has no packed maps of its alphamaps";
            if (packed.Index.width != data.alphamapResolution) return "the packed maps do not have the alphamap size";

            string folder = System.IO.Path.GetDirectoryName(AssetDatabase.GetAssetPath(data))?.Replace('\\', '/');
            string path = AssetDatabase.GenerateUniqueAssetPath(folder + "/" + data.name + " Controls.asset");
            var maps = ScriptableObject.CreateInstance<LoogaControlMaps>();
            maps.name = data.name + " Controls";
            AssetDatabase.CreateAsset(maps, path);
            StoreMaps(maps, packed);
            AssetDatabase.SaveAssetIfDirty(maps);
            Unload(maps);

            Undo.RecordObject(binding.Owner, "Store control maps packed");
            binding.ControlMaps = maps;
            EditorUtility.SetDirty(binding.Owner);
            // The binding reads the stored maps now, so the alphamaps can get small.
            data.alphamapResolution = SmallAlphamapResolution;
            EditorUtility.SetDirty(data);
            EditorSceneManager.MarkSceneDirty(binding.Owner.gameObject.scene);
            return null;
        }

        /// <summary>
        /// Moves the texture layers of a terrain back into its terrain data: alphamaps of the stored size with the 4
        /// stored layers of each texel. The asset stays on disk. Returns null on success, else the reason.
        /// </summary>
        internal static string ConvertToAlphamaps(LoogaTerrainSurfaceBinding binding)
        {
            UnityEngine.Terrain terrain = binding.Source;
            TerrainData data = terrain.terrainData;
            LoogaControlMaps maps = binding.ControlMaps;
            if (!data || !maps || !maps.IsValid) return "the terrain has no stored control maps";

            int resolution = maps.Index.width;
            byte[] index = ReadMip0(maps.Index);
            byte[] weight = ReadMip0(maps.Weight);
            data.alphamapResolution = resolution;
            int layers = data.alphamapLayers;
            for (int row = 0; row < resolution; row += RestoreRows)
            {
                int rows = Mathf.Min(RestoreRows, resolution - row);
                var band = new float[rows, resolution, layers];
                for (int y = 0; y < rows; y++)
                {
                    for (int x = 0; x < resolution; x++)
                    {
                        int texel = ((row + y) * resolution + x) * 4;
                        for (int k = 0; k < 4; k++)
                        {
                            // The index map holds layer / 255 in 8 bits, so the byte is the layer.
                            int layer = index[texel + k];
                            if (layer < layers) band[y, x, layer] += weight[texel + k] / 255f;
                        }
                    }
                }
                data.SetAlphamaps(0, row, band);
            }
            Undo.RecordObject(binding.Owner, "Store control maps in terrain data");
            binding.ControlMaps = null;
            EditorUtility.SetDirty(binding.Owner);
            EditorUtility.SetDirty(data);
            EditorSceneManager.MarkSceneDirty(binding.Owner.gameObject.scene);
            return null;
        }

        private static byte[] ReadMip0(Texture texture)
        {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(texture, 0, TextureFormat.RGBA32);
            request.WaitForCompletion();
            if (request.hasError) throw new InvalidOperationException("The GPU readback of " + texture.name + " failed.");
            return request.GetData<byte>().ToArray();
        }
        #endregion
    }
}
