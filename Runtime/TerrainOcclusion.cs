using System;
using LoogaSoft.Instancing;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Profiling;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Rejects terrain patches behind hills and other opaque objects, with the shared depth of the last frame. It works for
    /// each game camera whose renderer has the InstanceOcclusionRendererFeature.
    /// </summary>
    internal static class TerrainOcclusion
    {
        private const float MinimumDepthBias = 0.0000001f;
        // GPU sampler: gives the GPU time of the Hi-Z occlusion test.
        private static readonly CustomSampler GpuSample = CustomSampler.Create("Looga Terrain Hi-Z", true);
        private static CommandBuffer _commands;
        private static IDisposable _consumer;

        /// <summary>Size of the depth that the last camera used. Zero when it had no valid depth.</summary>
        internal static Vector2Int DepthSize { get; private set; }

        /// <summary>Asks the renderer feature for the depth. The terrain renderer calls this with its first terrain.</summary>
        internal static void Start()
        {
            if (!TerrainRenderer.OcclusionCulling) return;

            _consumer ??= InstanceVisibility.RegisterConsumer(InstanceVisibilityConsumerKind.Terrain);
        }

        internal static void Stop()
        {
            _consumer?.Dispose();
            _consumer = null;
            _commands?.Dispose();
            _commands = null;
            DepthSize = default;
        }

        internal static void Cull(Camera camera)
        {
            DepthSize = default;
            if (_consumer == null || camera.cameraType != CameraType.Game || camera.stereoEnabled
                || SystemInfo.graphicsDeviceType != GraphicsDeviceType.Direct3D12
                || !SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat, GraphicsFormatUsage.LoadStore)
                || !InstanceVisibility.TryGet(camera, out InstanceVisibilityContext visibility)) return;

            DepthSize = new Vector2Int(visibility.Width, visibility.Height);
            _commands ??= new CommandBuffer { name = "Looga Terrain Hi-Z" };
            _commands.Clear();
            _commands.BeginSample(GpuSample);
            TerrainRenderer.CullOccluded(camera, _commands, visibility.DepthPyramid, visibility.ViewProjection,
                visibility.Width, visibility.Height, visibility.Levels, Mathf.Max(MinimumDepthBias, visibility.Bias),
                visibility.Measure, visibility.SampleId);
            _commands.EndSample(GpuSample);
            Graphics.ExecuteCommandBuffer(_commands);
        }
    }
}
