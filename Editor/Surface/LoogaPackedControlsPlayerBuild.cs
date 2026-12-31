using System;
using System.Collections;
using System.Collections.Generic;
using System.Linq;
using System.Reflection;
using System.Threading.Tasks;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Surface.Editor
{
    /// <summary>
    /// Ships one compact control map for each terrain in player builds (<see cref="LoogaPackedControls.EncodeCompact"/>).
    /// A terrain with packed storage (<see cref="LoogaTerrainSurfaceBinding.ControlMaps"/>) ships it instead of its two
    /// stored maps. For a terrain whose binding packs its control maps
    /// (<see cref="LoogaTerrainSurfaceBinding.PackControls"/>), the build also gives the terrain a copy of its terrain data
    /// with 16 x 16 control maps. The assets do not change.
    /// </summary>
    /// <remarks>
    /// A player does not update the stamp world, and the surface and the terrain ground read only the packed maps.
    /// Unity always loads the control maps of a terrain data, readable and with mips: 45 MB for each 1 km tile with 30
    /// layers at 1024 x 1024, and 2.45 GB of GPU memory in Kubera World. The compact map uses an eighth of that and only
    /// GPU memory. Components that reference the terrain data, such as the terrain collider, get the copy. The result
    /// depends on the scene and its terrain data assets, so an incremental build processes the scene again when the
    /// control maps change. Increase the callback version when the step changes.
    /// </remarks>
    [BuildCallbackVersion(2)]
    internal sealed class LoogaPackedControlsPlayerBuild : IProcessSceneWithReport
    {
        // The smallest control map size of a terrain data.
        private const int ShippedControlResolution = 16;
        // Texels in one block of the parallel encoding.
        private const int EncodeBlock = 65536;
        // Types that can hold a terrain data reference, by type. Filled on first use.
        private static readonly Dictionary<Type, bool> ReferencesTerrainData = new();

        // After the other scene steps, which do not read the control maps.
        public int callbackOrder => 100;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            // Play mode in the editor processes scenes without a report.
            if (report == null) return;

            var copies = new Dictionary<TerrainData, TerrainData>();
            long before = 0;
            long after = 0;
            int stored = 0;
            var error = new CompactResult();
            GameObject[] roots = scene.GetRootGameObjects();
            LoogaTerrain[] worlds = roots.SelectMany(root => root.GetComponentsInChildren<LoogaTerrain>()).ToArray();
            foreach (GameObject root in roots)
            {
                foreach (LoogaTerrainTile tile in root.GetComponentsInChildren<LoogaTerrainTile>())
                {
                    // The scene of a build is not active, so its tiles have no world yet.
                    LoogaTerrain world = Array.Find(worlds, item => item.enabled && item.Contains(tile.transform));
                    if (!tile.enabled || !world || !world.FindSurface(tile.transform)) continue;

                    LoogaTerrainSurfaceBinding binding = tile.Surface;
                    if (binding.StoresPackedControls)
                    {
                        // Its terrain data already has small alphamaps.
                        LoogaControlMaps maps = binding.ControlMaps;
                        if (!maps.IsValid) continue;

                        before += TextureBytes(maps.Index) + TextureBytes(maps.Weight);
                        Texture2D compact = Compact(maps.Index, maps.Weight, maps.name + " Compact", ref error);
                        after += TextureBytes(compact);
                        Ship(tile, compact);
                        stored++;
                        continue;
                    }
                    if (!world.PackControls) continue;
                    if (!tile.TryGetComponent(out UnityEngine.Terrain terrain)) continue;

                    TerrainData data = terrain.terrainData;
                    if (!data || copies.ContainsKey(data)) continue;
                    if (data.alphamapTextureCount == 0 || data.alphamapTextureCount > LoogaPackedControls.MaxControls) continue;

                    if (!TryPack(data, ref error, out Texture2D controls))
                    {
                        throw new BuildFailedException("[Looga Terrain] The control maps of " + data.name +
                            " could not be packed. The GPU needs compute shader support.");
                    }
                    foreach (Texture2D control in data.alphamapTextures)
                    {
                        before += UnityEngine.Profiling.Profiler.GetRuntimeMemorySizeLong(control);
                    }
                    after += TextureBytes(controls);
                    Ship(tile, controls);
                    copies.Add(data, CreateShippedData(data));
                }
            }
            if (copies.Count == 0 && stored == 0) return;

            int references = copies.Count > 0 ? ReplaceReferences(scene, copies) : 0;
            Debug.Log("[Looga Terrain] Control maps of scene " + scene.name + ": " + (copies.Count + stored) +
                " terrains ship compact control maps (" + (after >> 20) + " MB) instead of their control maps (" +
                (before >> 20) + " MB). " + references + " terrain data references now use the copies with small control " +
                "maps. " + error);
        }

        // The compact map replaces the packed storage asset, so the build does not ship its maps.
        private static void Ship(LoogaTerrainTile tile, Texture2D controls)
        {
            var serialized = new SerializedObject(tile);
            serialized.FindProperty("_data.ShippedControls").objectReferenceValue = controls;
            serialized.FindProperty("_data.ControlMaps").objectReferenceValue = null;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        // Packs the control maps on the GPU and makes the compact map from the result.
        private static bool TryPack(TerrainData data, ref CompactResult error, out Texture2D controls)
        {
            controls = null;
            var packed = new LoogaPackedControls();
            try
            {
                packed.Pack(data.alphamapTextures);
                if (!packed.IsValid) return false;

                controls = Compact(packed.Index, packed.Weight, data.name + " Compact Controls", ref error);
                return true;
            }
            finally
            {
                packed.Release();
            }
        }

        // The weight differences of the compact maps in mip 0.
        private struct CompactResult
        {
            public long Texels;
            public long Changed;
            public double Sum;
            public float Largest;

            public override string ToString()
            {
                return string.Format(System.Globalization.CultureInfo.InvariantCulture,
                    "Weights that changed by more than 0.4 %: {0:F2} % of the texels, largest {1:F1} %, mean {2:F3} %.",
                    Changed * 100.0 / Math.Max(Texels, 1), Largest * 100f, Sum * 100.0 / Math.Max(Texels, 1));
            }
        }

        // The compact map of an index map and a weight map, as a texture that the scene can store.
        private static Texture2D Compact(Texture index, Texture weight, string name, ref CompactResult result)
        {
            int mips = index.mipmapCount;
            var texture = new Texture2D(index.width, index.height, GraphicsFormat.R8G8B8A8_UNorm, mips,
                mips > 1 ? TextureCreationFlags.MipChain : TextureCreationFlags.None)
            {
                name = name,
                filterMode = FilterMode.Point,
                wrapMode = TextureWrapMode.Clamp,
                anisoLevel = 0
            };
            for (int mip = 0; mip < mips; mip++)
            {
                Color32[] indices = Read(index, mip, name);
                Color32[] weights = Read(weight, mip, name);
                var errors = new float[indices.Length];
                int blocks = (indices.Length + EncodeBlock - 1) / EncodeBlock;
                Parallel.For(0, blocks, block =>
                {
                    int end = Math.Min((block + 1) * EncodeBlock, indices.Length);
                    for (int texel = block * EncodeBlock; texel < end; texel++)
                    {
                        Color32 layers = indices[texel];
                        Color32 layerWeights = weights[texel];
                        LoogaPackedControls.Sort(ref layers, ref layerWeights);
                        indices[texel] = LoogaPackedControls.EncodeCompact(layers, layerWeights);
                        errors[texel] = LoogaPackedControls.CompactError(indices[texel], layerWeights);
                    }
                });
                if (mip == 0)
                {
                    foreach (float error in errors)
                    {
                        result.Texels++;
                        if (error > 0.004f) result.Changed++;
                        result.Sum += error;
                        result.Largest = Mathf.Max(result.Largest, error);
                    }
                }
                texture.SetPixelData(indices, mip);
            }
            texture.Apply(false, false);
            // The player uploads the texture and then frees the CPU copy. The editor keeps the data for the build.
            var serialized = new SerializedObject(texture);
            serialized.FindProperty("m_IsReadable").boolValue = false;
            serialized.ApplyModifiedPropertiesWithoutUndo();
            return texture;
        }

        private static Color32[] Read(Texture source, int mip, string name)
        {
            AsyncGPUReadbackRequest request = AsyncGPUReadback.Request(source, mip, TextureFormat.RGBA32);
            request.WaitForCompletion();
            if (request.hasError)
            {
                throw new BuildFailedException("[Looga Terrain] The GPU readback for " + name + " failed.");
            }
            return request.GetData<Color32>().ToArray();
        }

        private static long TextureBytes(Texture2D texture)
        {
            long bytes = 0;
            for (int mip = 0; mip < texture.mipmapCount; mip++)
            {
                bytes += (long)Mathf.Max(1, texture.width >> mip) * Mathf.Max(1, texture.height >> mip) * 4;
            }
            return bytes;
        }

        // A copy of the terrain data with the same layers and the smallest control maps. Heights, holes, details and
        // trees stay.
        private static TerrainData CreateShippedData(TerrainData data)
        {
            TerrainData copy = Object.Instantiate(data);
            copy.name = data.name;
            copy.alphamapResolution = ShippedControlResolution;
            return copy;
        }

        // Points every terrain data reference in the scene to the copy: terrains, terrain colliders and components
        // with terrain data fields. Returns the number of replaced references.
        private static int ReplaceReferences(Scene scene, Dictionary<TerrainData, TerrainData> copies)
        {
            int replaced = 0;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (UnityEngine.Terrain terrain in root.GetComponentsInChildren<UnityEngine.Terrain>(true))
                {
                    if (terrain.terrainData && copies.TryGetValue(terrain.terrainData, out TerrainData copy))
                    {
                        terrain.terrainData = copy;
                        replaced++;
                    }
                }
                foreach (TerrainCollider collider in root.GetComponentsInChildren<TerrainCollider>(true))
                {
                    if (collider.terrainData && copies.TryGetValue(collider.terrainData, out TerrainData copy))
                    {
                        collider.terrainData = copy;
                        replaced++;
                    }
                }
                foreach (MonoBehaviour behaviour in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (!behaviour || !CanReference(behaviour.GetType())) continue;

                    replaced += ReplaceSerializedReferences(behaviour, copies);
                }
            }
            return replaced;
        }

        private static int ReplaceSerializedReferences(Object target, Dictionary<TerrainData, TerrainData> copies)
        {
            var serialized = new SerializedObject(target);
            SerializedProperty property = serialized.GetIterator();
            int replaced = 0;
            while (property.Next(true))
            {
                if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                if (property.objectReferenceValue is not TerrainData data) continue;
                if (!copies.TryGetValue(data, out TerrainData copy)) continue;

                property.objectReferenceValue = copy;
                replaced++;
            }
            if (replaced > 0)
            {
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            return replaced;
        }

        // True when the serialized fields of the type, or of the serializable types in them, can hold a terrain data.
        // Most components cannot, so the step reads the serialized data of only a few.
        private static bool CanReference(Type type)
        {
            if (ReferencesTerrainData.TryGetValue(type, out bool result)) return result;

            result = HasTerrainDataField(type, 0);
            ReferencesTerrainData[type] = result;
            return result;
        }

        private static bool HasTerrainDataField(Type type, int depth)
        {
            const BindingFlags flags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
                BindingFlags.DeclaredOnly;
            for (Type current = type; current != null && current != typeof(MonoBehaviour); current = current.BaseType)
            {
                foreach (FieldInfo field in current.GetFields(flags))
                {
                    if (field.IsNotSerialized) continue;

                    Type fieldType = ElementType(field.FieldType);
                    if (typeof(TerrainData).IsAssignableFrom(fieldType)) return true;
                    if (depth >= 3 || typeof(Object).IsAssignableFrom(fieldType) || fieldType.IsPrimitive) continue;
                    if (fieldType.IsEnum || fieldType == typeof(string)) continue;
                    if (!fieldType.IsSerializable && !fieldType.IsValueType) continue;
                    if (fieldType.Namespace != null && fieldType.Namespace.StartsWith("UnityEngine")) continue;
                    if (HasTerrainDataField(fieldType, depth + 1)) return true;
                }
            }
            return false;
        }

        private static Type ElementType(Type type)
        {
            if (type.IsArray) return type.GetElementType();
            if (type.IsGenericType && typeof(IList).IsAssignableFrom(type)) return type.GetGenericArguments()[0];

            return type;
        }
    }
}
