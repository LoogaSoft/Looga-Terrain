using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace LoogaSoft.Terrain.Water
{
    /// <summary>
    /// Gives the water the depth and the color behind its surface. While a water surface is enabled, each base camera makes
    /// both textures, also when the URP asset and the camera do not ask for them.
    /// </summary>
    internal static class WaterCameraTextures
    {
        // Draws nothing. URP makes the textures that the passes of a camera ask for.
        private sealed class InputPass : ScriptableRenderPass
        {
            internal InputPass()
            {
                // An earlier event can make URP draw the depth of the scene a second time.
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
                ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Color);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
            }
        }

        private static InputPass _pass;
        private static int _surfaces;

        /// <summary>A water surface calls this when it turns on, and <see cref="Release"/> when it turns off.</summary>
        internal static void Request()
        {
            if (_surfaces++ > 0) return;

            RenderPipelineManager.beginCameraRendering += OnBeginCameraRendering;
        }

        internal static void Release()
        {
            if (--_surfaces > 0) return;

            RenderPipelineManager.beginCameraRendering -= OnBeginCameraRendering;
        }

        private static void OnBeginCameraRendering(ScriptableRenderContext context, Camera camera)
        {
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView) return;

            ScriptableRenderer renderer;
            if (camera.TryGetComponent(out UniversalAdditionalCameraData data))
            {
                if (data.renderType != CameraRenderType.Base) return;

                renderer = data.scriptableRenderer;
            }
            else
            {
                UniversalRenderPipelineAsset pipeline = UniversalRenderPipeline.asset;
                renderer = pipeline ? pipeline.scriptableRenderer : null;
            }
            renderer?.EnqueuePass(_pass ??= new InputPass());
        }
    }
}
