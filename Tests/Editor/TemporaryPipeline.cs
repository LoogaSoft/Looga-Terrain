using System;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Tests
{
    // A plain URP asset without renderer features and without camera textures. The assets of the project do not change.
    internal sealed class TemporaryPipeline : IDisposable
    {
        private readonly RenderPipelineAsset _default = GraphicsSettings.defaultRenderPipeline;
        private readonly RenderPipelineAsset _quality = QualitySettings.renderPipeline;
        private readonly UniversalRendererData _renderer = ScriptableObject.CreateInstance<UniversalRendererData>();
        private readonly UniversalRenderPipelineAsset _pipeline;

        internal TemporaryPipeline()
        {
            _pipeline = UniversalRenderPipelineAsset.Create(_renderer);
            _pipeline.supportsCameraDepthTexture = false;
            _pipeline.supportsCameraOpaqueTexture = false;
            // An empty scene must not unload them.
            _renderer.hideFlags = _pipeline.hideFlags = HideFlags.HideAndDontSave;
            GraphicsSettings.defaultRenderPipeline = QualitySettings.renderPipeline = _pipeline;
        }

        internal void UseDeferred()
        {
            _renderer.renderingMode = RenderingMode.Deferred;
        }

        public void Dispose()
        {
            GraphicsSettings.defaultRenderPipeline = _default;
            QualitySettings.renderPipeline = _quality;
            foreach (ScriptableRendererFeature feature in _renderer.rendererFeatures)
            {
                Object.DestroyImmediate(feature);
            }
            Object.DestroyImmediate(_pipeline);
            Object.DestroyImmediate(_renderer);
        }
    }
}
