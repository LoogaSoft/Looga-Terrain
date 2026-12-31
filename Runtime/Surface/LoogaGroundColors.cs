using LoogaSoft.GlobalIllumination;
using Unity.Burst;
using Unity.Collections;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain.Surface
{
    /// <summary>
    /// Gives the global illumination the ground colors of a terrain with a Looga surface: the mean colors of the layers in
    /// the packed control maps. The terrain data alphamaps do not hold these layers. The colors come some frames after the
    /// request, so the main thread does not wait for the graphics card.
    /// </summary>
    internal static class LoogaGroundColors
    {
        // The control map mip to read: one color for approximately 4 m of a 1 km terrain.
        private const int Size = 256;
        private static readonly Color DefaultAlbedo = new(0.2f, 0.2f, 0.2f);

#if UNITY_EDITOR
        [UnityEditor.InitializeOnLoadMethod]
#endif
        [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
        private static void Register()
        {
            LoogaGiColors.GroundColors = Read;
        }

        private static LoogaGiColors.Ground Read(UnityEngine.Terrain terrain)
        {
            if (!LoogaTerrainTile.TryGet(terrain, out LoogaTerrainSurfaceBinding binding) || !binding.Surface) return null;

            LoogaPackedControls controls = binding.PackedControls;
            if (controls == null) return null;

            int mip = 0;
            while (mip < controls.MipCount - 1 && controls.Index.width >> (mip + 1) >= Size)
            {
                mip++;
            }
            var reading = new Reading
            {
                Ground = new LoogaGiColors.Ground
                {
                    Width = Mathf.Max(1, controls.Index.width >> mip),
                    Height = Mathf.Max(1, controls.Index.height >> mip)
                },
                Means = new Color[LoogaTerrainSurface.MaxLayers]
            };
            for (int layer = 0; layer < reading.Means.Length; layer++)
            {
                reading.Means[layer] = binding.Surface.TryGetMeanColor(layer, out Color mean) ? mean : DefaultAlbedo;
            }

            // The graphics card returns the maps in this order.
            bool compact = controls.IsCompact;
            Request(controls.Index, mip, request => OnIndices(reading, request, compact));
            if (!compact)
            {
                Request(controls.Weight, mip, request => OnWeights(reading, request));
            }
            return reading.Ground;
        }

        // The maps can have no CPU copy, so the GPU copies the mip to a target that it can read back.
        private static void Request(Texture map, int mip, System.Action<AsyncGPUReadbackRequest> onRead)
        {
            RenderTexture target = RenderTexture.GetTemporary(Mathf.Max(1, map.width >> mip), Mathf.Max(1, map.height >> mip),
                0, GraphicsFormat.R8G8B8A8_UNorm);
            Graphics.CopyTexture(map, 0, mip, target, 0, 0);
            AsyncGPUReadback.Request(target, 0, onRead);
            RenderTexture.ReleaseTemporary(target);
        }

        private static void OnIndices(Reading reading, AsyncGPUReadbackRequest request, bool compact)
        {
            if (request.hasError)
            {
                Fail(reading);
            }
            else if (compact)
            {
                using var weights = new NativeArray<Color32>(0, Allocator.TempJob);
                Blend(reading, request.GetData<Color32>(), weights);
            }
            else
            {
                // The data of a request lives for one frame only.
                reading.Indices = request.GetData<Color32>().ToArray();
            }
        }

        private static void OnWeights(Reading reading, AsyncGPUReadbackRequest request)
        {
            if (request.hasError || reading.Indices == null)
            {
                Fail(reading);
                return;
            }

            using var indices = new NativeArray<Color32>(reading.Indices, Allocator.TempJob);
            reading.Indices = null;
            Blend(reading, indices, request.GetData<Color32>());
        }

        // One default color, so the terrain does not wait for a map that never comes.
        private static void Fail(Reading reading)
        {
            reading.Ground.Width = 1;
            reading.Ground.Height = 1;
            reading.Ground.Albedo = new[] { DefaultAlbedo };
        }

        private static void Blend(Reading reading, NativeArray<Color32> indices, NativeArray<Color32> weights)
        {
            using var means = new NativeArray<Color>(reading.Means, Allocator.TempJob);
            using var albedo = new NativeArray<Color>(indices.Length, Allocator.TempJob);
            new BlendJob { Indices = indices, Weights = weights, Means = means, Albedo = albedo }.Run();
            reading.Ground.Albedo = albedo.ToArray();
        }

        private sealed class Reading
        {
            public LoogaGiColors.Ground Ground;
            public Color[] Means;
            // Only while the weights are not read yet.
            public Color32[] Indices;
        }

        // The layer colors of each texel by their weights. Without weights the index map is compact and holds both.
        [BurstCompile]
        private struct BlendJob : IJob
        {
            [ReadOnly] public NativeArray<Color32> Indices;
            [ReadOnly] public NativeArray<Color32> Weights;
            [ReadOnly] public NativeArray<Color> Means;
            public NativeArray<Color> Albedo;

            public void Execute()
            {
                bool compact = Weights.Length == 0;
                for (int texel = 0; texel < Albedo.Length; texel++)
                {
                    Color32 layers = Indices[texel];
                    Vector4 weights;
                    if (compact)
                    {
                        LoogaPackedControls.DecodeCompact(Indices[texel], out layers, out weights);
                    }
                    else
                    {
                        Color32 stored = Weights[texel];
                        weights = new Vector4(stored.r, stored.g, stored.b, stored.a);
                    }
                    Color sum = MeanOf(layers.r) * weights.x + MeanOf(layers.g) * weights.y + MeanOf(layers.b) * weights.z +
                        MeanOf(layers.a) * weights.w;
                    float total = weights.x + weights.y + weights.z + weights.w;
                    Albedo[texel] = total > 0f ? sum / total : Means[0];
                }
            }

            private Color MeanOf(int layer)
            {
                return Means[Mathf.Min(layer, Means.Length - 1)];
            }
        }
    }
}
