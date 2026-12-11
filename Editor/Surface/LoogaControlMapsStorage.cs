using System;
using System.Collections.Generic;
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
    /// </remarks>
    [InitializeOnLoad]
    internal static class LoogaControlMapsStorage
    {
        private const string StoreMenu = "Tools/Looga/Terrain/Store Control Maps Packed";
        private const string RestoreMenu = "Tools/Looga/Terrain/Store Control Maps In Terrain Data";
        // The smallest alphamap size of a terrain data.
        private const int SmallAlphamapResolution = 16;
        // Rows of alphamaps that the reverse writes at once (2048 x 256 x 32 layers of floats: 64 MB).
        private const int RestoreRows = 256;

        static LoogaControlMapsStorage()
        {
            LoogaTerrainSurfaceBinding.StoreControls = Store;
        }

        // Copies the live packed maps into the asset of the binding, as new sub-assets, and marks the asset changed.
        private static bool Store(LoogaTerrainSurfaceBinding binding, bool writeFile)
        {
            LoogaControlMaps maps = binding.ControlMaps;
            LoogaPackedControls packed = binding.PackedControls;
            if (!maps || packed == null || !packed.IsValid || !EditorUtility.IsPersistent(maps)) return false;

            ReplaceMaps(maps, ReadBack(packed.Index, maps.name + " Index"), ReadBack(packed.Weight, maps.name + " Weight"));
            if (writeFile)
            {
                AssetDatabase.SaveAssetIfDirty(maps);
                Unload(maps);
            }
            return true;
        }

        /// <summary>
        /// Reads a packed map with all mips from the GPU into a texture that an asset can store: RGBA8, point filter,
        /// clamp, not readable once saved (the player and the next editor load keep no CPU copy).
        /// </summary>
        internal static Texture2D ReadBack(Texture source, string name)
        {
            int mips = source.mipmapCount;
            var texture = new Texture2D(source.width, source.height, GraphicsFormat.R8G8B8A8_UNorm, mips,
                mips > 1 ? TextureCreationFlags.MipChain : TextureCreationFlags.None)
            {
                name = name,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0
            };
            for (int mip = 0; mip < mips; mip++)
            {
                AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(source, mip, TextureFormat.RGBA32);
                request.WaitForCompletion();
                if (request.hasError)
                {
                    Object.DestroyImmediate(texture);
                    throw new InvalidOperationException("The GPU readback of " + name + " failed.");
                }
                texture.SetPixelData(request.GetData<byte>(), mip);
            }
            texture.Apply(false, false);
            var serialized = new SerializedObject(texture);
            serialized.FindProperty("m_IsReadable").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return texture;
        }

        private static void ReplaceMaps(LoogaControlMaps maps, Texture2D index, Texture2D weight)
        {
            foreach (Texture2D old in new[] { maps.Index, maps.Weight })
            {
                if (!old || !AssetDatabase.IsSubAsset(old)) continue;
                AssetDatabase.RemoveObjectFromAsset(old);
                Object.DestroyImmediate(old, true);
            }
            AssetDatabase.AddObjectToAsset(index, maps);
            AssetDatabase.AddObjectToAsset(weight, maps);
            maps.SetMaps(index, weight);
            EditorUtility.SetDirty(maps);
        }

        // After a save the maps in memory still hold their CPU data. The next read loads them from the file without it.
        private static void Unload(LoogaControlMaps maps)
        {
            if (maps.Index) Resources.UnloadAsset(maps.Index);
            if (maps.Weight) Resources.UnloadAsset(maps.Weight);
        }

        #region Conversion
        [MenuItem(StoreMenu)]
        private static void StoreMenuItem()
        {
            int converted = 0;
            foreach (LoogaTerrainSurfaceBinding binding in Targets())
            {
                if (binding.StoresPackedControls) continue;
                string error = ConvertToPacked(binding);
                if (error == null) converted++;
                else Debug.LogWarning("[Looga Terrain] " + binding.name + ": " + error, binding);
            }
            Debug.Log("[Looga Terrain] Packed control map storage: " + converted + " terrains converted. Save the scene " +
                "to keep the change.");
        }

        [MenuItem(RestoreMenu)]
        private static void RestoreMenuItem()
        {
            int restored = 0;
            foreach (LoogaTerrainSurfaceBinding binding in Targets())
            {
                if (!binding.StoresPackedControls) continue;
                string error = ConvertToAlphamaps(binding);
                if (error == null) restored++;
                else Debug.LogWarning("[Looga Terrain] " + binding.name + ": " + error, binding);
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
                if (selected.TryGetComponent(out LoogaTerrainSurfaceBinding binding)) bindings.Add(binding);
            }
            if (bindings.Count == 0)
            {
                bindings.AddRange(Object.FindObjectsByType<LoogaTerrainSurfaceBinding>(FindObjectsSortMode.None));
            }
            bindings.RemoveAll(binding => !binding.isActiveAndEnabled || !binding.TryGetComponent(out UnityEngine.Terrain _));
            return bindings;
        }

        /// <summary>
        /// Moves the texture layers of a terrain into packed storage: stores the packed maps that the binding reads now
        /// in a new asset next to the terrain data, assigns it, and gives the terrain data 16 x 16 alphamaps. Returns
        /// null on success, else the reason.
        /// </summary>
        internal static string ConvertToPacked(LoogaTerrainSurfaceBinding binding)
        {
            var terrain = binding.GetComponent<UnityEngine.Terrain>();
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
            ReplaceMaps(maps, ReadBack(packed.Index, maps.name + " Index"), ReadBack(packed.Weight, maps.name + " Weight"));
            AssetDatabase.SaveAssetIfDirty(maps);
            Unload(maps);

            Undo.RecordObject(binding, "Store control maps packed");
            binding.ControlMaps = maps;
            EditorUtility.SetDirty(binding);
            // The binding reads the stored maps now, so the alphamaps can get small.
            data.alphamapResolution = SmallAlphamapResolution;
            EditorUtility.SetDirty(data);
            EditorSceneManager.MarkSceneDirty(binding.gameObject.scene);
            return null;
        }

        /// <summary>
        /// Moves the texture layers of a terrain back into its terrain data: alphamaps of the stored size with the 4
        /// stored layers of each texel. The asset stays on disk. Returns null on success, else the reason.
        /// </summary>
        internal static string ConvertToAlphamaps(LoogaTerrainSurfaceBinding binding)
        {
            var terrain = binding.GetComponent<UnityEngine.Terrain>();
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
            Undo.RecordObject(binding, "Store control maps in terrain data");
            binding.ControlMaps = null;
            EditorUtility.SetDirty(binding);
            EditorUtility.SetDirty(data);
            EditorSceneManager.MarkSceneDirty(binding.gameObject.scene);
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
