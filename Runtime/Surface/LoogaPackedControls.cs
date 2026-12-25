using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace LoogaSoft.Terrain.Surface
{
    /// <summary>
    /// The packed control maps of one terrain: the 4 strongest splat layers of each texel in two RGBA8 maps. The index
    /// map holds the layer indices / 255 and the weight map their weights with a sum of 1. Each mip packs the same mip
    /// of the splat control maps. A terrain with 30 layers has 8 RGBA32 control maps, so the packed maps use a quarter
    /// of their memory. The Looga terrain surface and the terrain ground read the packed maps and filter them in the
    /// shader (LoogaTerrainControlPacked.hlsl).
    /// </summary>
    /// <remarks>
    /// In the editor the maps are render textures that the GPU packs from the control maps of the terrain data. A
    /// player build ships one compact map (<see cref="EncodeCompact"/>) and terrain data with small control maps
    /// (LoogaPackedControlsPlayerBuild).
    /// </remarks>
    public sealed class LoogaPackedControls
    {
        /// <summary>The largest number of control maps that the pack shader reads (32 layers).</summary>
        public const int MaxControls = 8;
        // The largest possible weights of the second, third and fourth layer, of 255: a sorted slot cannot have more.
        private const int CompactSecondMaximum = 127;
        private const int CompactThirdMaximum = 85;
        private const int CompactFourthMaximum = 63;

        private const string ComputeName = "LoogaControlPack";
        private static readonly int[] ControlIds = CreateControlIds();
        private static readonly int IndexId = Shader.PropertyToID("_PackIndex");
        private static readonly int WeightId = Shader.PropertyToID("_PackWeight");
        private static readonly int SizeId = Shader.PropertyToID("_PackSize");
        private static readonly int RectId = Shader.PropertyToID("_PackRect");
        private static readonly int[] Size = new int[4];
        private static readonly int[] DispatchRect = new int[4];
        private static ComputeShader s_compute;
        private static int s_kernel = -1;

        private RenderTexture _liveIndex;
        private RenderTexture _liveWeight;
        private Texture2D _shippedIndex;
        private Texture2D _shippedWeight;

        /// <summary>
        /// Gets the index map: the layer indices / 255 of the 4 strongest layers, sorted by weight. When
        /// <see cref="IsCompact"/> is true, it is the compact map, which holds the weights too.
        /// </summary>
        public Texture Index => _shippedIndex ? _shippedIndex : _liveIndex;
        /// <summary>
        /// Gets the weight map: the weights of the layers in the index map, with a sum of 1. Null for a compact map.
        /// </summary>
        public Texture Weight => _shippedWeight ? _shippedWeight : _liveWeight;
        /// <summary>True when one compact map holds the layers and their weights (player builds).</summary>
        public bool IsCompact { get; private set; }
        /// <summary>The value that tells the shaders how to read the maps: 1 for two maps, 2 for one compact map.</summary>
        internal float ShaderMode => IsCompact ? 2f : 1f;
        /// <summary>True when the maps exist.</summary>
        public bool IsValid => Index && (IsCompact || Weight);
        /// <summary>True when the maps are stored textures and not from the GPU.</summary>
        public bool IsShipped => _shippedIndex && (IsCompact || _shippedWeight);
        public int MipCount => IsValid ? Index.mipmapCount : 0;

        /// <summary>
        /// Packs the control maps on the GPU into render textures of the same size and mip count. Returns true when the
        /// map objects changed, for example after a size change. The callers must then bind the maps again.
        /// </summary>
        public bool Pack(Texture[] controls)
        {
            return Pack(controls, new RectInt(0, 0, int.MaxValue / 2, int.MaxValue / 2));
        }

        /// <summary>
        /// Packs one region of the control maps, in mip 0 texels, and the texels of the lower mips that cover it. New
        /// or resized maps are packed completely. Returns true when the map objects changed.
        /// </summary>
        public bool Pack(Texture[] controls, RectInt region)
        {
            if (controls == null || controls.Length == 0 || controls.Length > MaxControls || !controls[0])
            {
                bool hadMaps = IsValid;
                Release();
                return hadMaps;
            }
            if (!LoadCompute())
            {
                bool hadMaps = IsValid;
                Release();
                return hadMaps;
            }

            Texture first = controls[0];
            int mips = first.mipmapCount;
            bool changed = IsShipped || !_liveIndex || !_liveWeight || _liveIndex.width != first.width
                || _liveIndex.height != first.height || _liveIndex.mipmapCount != mips;
            if (changed)
            {
                Release();
                _liveIndex = CreateTarget("Looga Packed Control Index", first.width, first.height, mips);
                _liveWeight = CreateTarget("Looga Packed Control Weight", first.width, first.height, mips);
                region = new RectInt(0, 0, first.width, first.height);
            }
            int minX = Mathf.Clamp(region.xMin, 0, first.width);
            int minY = Mathf.Clamp(region.yMin, 0, first.height);
            int maxX = Mathf.Clamp(region.xMax, minX, first.width);
            int maxY = Mathf.Clamp(region.yMax, minY, first.height);
            if (maxX <= minX || maxY <= minY) return changed;

            for (int control = 0; control < MaxControls; control++)
            {
                // Unused slots take the first map: the kernel does not read them, but each slot needs a texture.
                Texture map = control < controls.Length && controls[control] ? controls[control] : first;
                s_compute.SetTexture(s_kernel, ControlIds[control], map);
            }
            for (int mip = 0; mip < mips; mip++)
            {
                int width = Mathf.Max(1, first.width >> mip);
                int height = Mathf.Max(1, first.height >> mip);
                // The mip texels that hold any part of the region.
                int startX = minX >> mip;
                int startY = minY >> mip;
                int countX = Mathf.Min(width, ((maxX - 1) >> mip) + 1) - startX;
                int countY = Mathf.Min(height, ((maxY - 1) >> mip) + 1) - startY;
                s_compute.SetTexture(s_kernel, IndexId, _liveIndex, mip);
                s_compute.SetTexture(s_kernel, WeightId, _liveWeight, mip);
                Size[0] = width;
                Size[1] = height;
                Size[2] = controls.Length;
                Size[3] = mip;
                DispatchRect[0] = startX;
                DispatchRect[1] = startY;
                DispatchRect[2] = countX;
                DispatchRect[3] = countY;
                s_compute.SetInts(SizeId, Size);
                s_compute.SetInts(RectId, DispatchRect);
                s_compute.Dispatch(s_kernel, (countX + 7) / 8, (countY + 7) / 8, 1);
            }
            return changed;
        }

        /// <summary>
        /// Uses stored packed textures. Returns true when the map objects changed.
        /// </summary>
        public bool UseShipped(Texture2D index, Texture2D weight)
        {
            if (_shippedIndex == index && _shippedWeight == weight && !_liveIndex) return false;

            Release();
            _shippedIndex = index;
            _shippedWeight = weight;
            return true;
        }

        /// <summary>Uses the compact map of a player build. Returns true when the map object changed.</summary>
        public bool UseCompact(Texture2D map)
        {
            if (_shippedIndex == map && IsCompact && !_liveIndex) return false;

            Release();
            _shippedIndex = map;
            IsCompact = map;
            return true;
        }

        /// <summary>Releases the render textures. Shipped textures belong to the scene, so they stay.</summary>
        public void Release()
        {
            DestroyTarget(ref _liveIndex);
            DestroyTarget(ref _liveWeight);
            _shippedIndex = null;
            _shippedWeight = null;
            IsCompact = false;
        }

        /// <summary>
        /// Packs one texel of the index map and the weight map into 32 bits. The strongest weight is not stored: it is the
        /// rest of the sum. Up to 3 layers keep their exact weights. 4 layers have smaller steps, so a weight can be
        /// wrong by 2 %. A 4th layer that is weaker than that error gives its weight to the others.
        /// LoogaTerrainControlPacked.hlsl reads the same layout.
        /// </summary>
        internal static Color32 EncodeCompact(Color32 indices, Color32 weights)
        {
            Sort(ref indices, ref weights);
            int sum = weights.r + weights.g + weights.b + weights.a;
            if (sum == 0) return new Color32((byte)(indices.r << 1 & 0xff), (byte)(indices.r >> 7), 0, 0);

            int threeSum = sum - weights.a;
            int second = Mathf.Min(Mathf.RoundToInt(weights.g * 255f / threeSum), CompactSecondMaximum);
            int third = Mathf.Min(Mathf.RoundToInt(weights.b * 255f / threeSum), CompactThirdMaximum);
            uint bits = (uint)(indices.r << 1 | indices.g << 6 | indices.b << 11 | second << 16 | third << 23);
            Color32 three = ToColor(bits);
            if (weights.a == 0) return three;

            second = Mathf.RoundToInt(weights.g * 255f / sum * 15f / CompactSecondMaximum);
            third = Mathf.RoundToInt(weights.b * 255f / sum * 15f / CompactThirdMaximum);
            int fourth = Mathf.RoundToInt(weights.a * 255f / sum * 7f / CompactFourthMaximum);
            Color32 four = ToColor(1u | (uint)(indices.r << 1 | indices.g << 6 | indices.b << 11 | indices.a << 16)
                | (uint)Mathf.Min(second, 15) << 21 | (uint)Mathf.Min(third, 15) << 25 | (uint)Mathf.Min(fourth, 7) << 29);
            return CompactError(four, weights) < CompactError(three, weights) ? four : three;
        }

        /// <summary>Reads one texel of a compact map: the layer indices and their weights (0 to 1, with a sum of 1).</summary>
        internal static void DecodeCompact(Color32 texel, out Color32 indices, out Vector4 weights)
        {
            uint bits = texel.r | (uint)texel.g << 8 | (uint)texel.b << 16 | (uint)texel.a << 24;
            indices = new Color32((byte)(bits >> 1 & 31), (byte)(bits >> 6 & 31), (byte)(bits >> 11 & 31), 0);
            if ((bits & 1) == 0)
            {
                weights = new Vector4(0f, bits >> 16 & 127, bits >> 23 & 127, 0f);
            }
            else
            {
                indices.a = (byte)(bits >> 16 & 31);
                weights = new Vector4(0f, (bits >> 21 & 15) * (CompactSecondMaximum / 15f),
                    (bits >> 25 & 15) * (CompactThirdMaximum / 15f), (bits >> 29) * (CompactFourthMaximum / 7f));
            }
            weights.x = 255f - weights.y - weights.z - weights.w;
            weights /= 255f;
        }

        /// <summary>The largest weight difference (0 to 1) between a compact texel and the sorted source weights.</summary>
        internal static float CompactError(Color32 texel, Color32 weights)
        {
            DecodeCompact(texel, out _, out Vector4 decoded);
            float scale = 1f / Mathf.Max(weights.r + weights.g + weights.b + weights.a, 1);
            return Mathf.Max(Mathf.Max(Mathf.Abs(decoded.x - weights.r * scale), Mathf.Abs(decoded.y - weights.g * scale)),
                Mathf.Max(Mathf.Abs(decoded.z - weights.b * scale), Mathf.Abs(decoded.w - weights.a * scale)));
        }

        // Sorts the slots by weight. The pack shader already does it, so this changes almost no texel.
        internal static void Sort(ref Color32 indices, ref Color32 weights)
        {
            for (int end = 3; end > 0; end--)
            {
                for (int slot = 0; slot < end; slot++)
                {
                    if (weights[slot] >= weights[slot + 1]) continue;

                    (weights[slot], weights[slot + 1]) = (weights[slot + 1], weights[slot]);
                    (indices[slot], indices[slot + 1]) = (indices[slot + 1], indices[slot]);
                }
            }
        }

        private static Color32 ToColor(uint bits)
        {
            return new Color32((byte)bits, (byte)(bits >> 8), (byte)(bits >> 16), (byte)(bits >> 24));
        }

        private static RenderTexture CreateTarget(string name, int width, int height, int mips)
        {
            var descriptor = new RenderTextureDescriptor(width, height, GraphicsFormat.R8G8B8A8_UNorm, 0)
            {
                enableRandomWrite = true,
                useMipMap = mips > 1,
                autoGenerateMips = false,
                mipCount = mips,
                sRGB = false
            };
            // The shader loads texels, so the filter mode does not matter. Point keeps a stray sample from blending
            // indices.
            var target = new RenderTexture(descriptor)
            {
                name = name,
                hideFlags = HideFlags.HideAndDontSave,
                wrapMode = TextureWrapMode.Clamp,
                filterMode = FilterMode.Point
            };
            target.Create();
            return target;
        }

        private static void DestroyTarget(ref RenderTexture target)
        {
            if (!target) return;

            target.Release();
            Object.DestroyImmediate(target);
            target = null;
        }

        private static bool LoadCompute()
        {
            if (s_compute && s_kernel >= 0) return true;
            if (!SystemInfo.supportsComputeShaders) return false;

            s_compute = Resources.Load<ComputeShader>(ComputeName);
            s_kernel = s_compute ? s_compute.FindKernel("Pack") : -1;
            return s_kernel >= 0;
        }

        private static int[] CreateControlIds()
        {
            var ids = new int[MaxControls];
            for (int index = 0; index < ids.Length; index++)
            {
                ids[index] = Shader.PropertyToID("_PackControl" + index);
            }
            return ids;
        }
    }
}
