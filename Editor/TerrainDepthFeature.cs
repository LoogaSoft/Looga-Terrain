using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Instancing.Universal;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering.Universal;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>
    /// The renderer feature that occlusion culling needs: it keeps the depth of the last frame. Each URP renderer of the game
    /// cameras needs one.
    /// </summary>
    internal static class TerrainDepthFeature
    {
        /// <summary>Gets the renderers of the enabled game cameras that do not have the feature.</summary>
        internal static List<ScriptableRendererData> FindMissing()
        {
            var missing = new List<ScriptableRendererData>();
            UniversalRenderPipelineAsset pipeline = UniversalRenderPipeline.asset;
            if (!pipeline) return missing;

            var renderers = new HashSet<ScriptableRenderer>();
            foreach (Camera camera in Camera.allCameras)
            {
                if (camera.cameraType != CameraType.Game) continue;

                renderers.Add(camera.TryGetComponent(out UniversalAdditionalCameraData data)
                    ? data.scriptableRenderer : pipeline.scriptableRenderer);
            }
            if (renderers.Count == 0)
            {
                renderers.Add(pipeline.scriptableRenderer);
            }
            for (int index = 0; index < pipeline.rendererDataList.Length; index++)
            {
                ScriptableRendererData data = pipeline.rendererDataList[index];
                if (data && renderers.Contains(pipeline.GetRenderer(index)) &&
                    !data.rendererFeatures.OfType<InstanceOcclusionRendererFeature>().Any())
                {
                    missing.Add(data);
                }
            }
            return missing;
        }

        /// <summary>Adds the feature to each renderer that needs it and saves the renderer assets.</summary>
        internal static void AddMissing()
        {
            foreach (ScriptableRendererData data in FindMissing())
            {
                const string UndoName = "Add Looga Temporal Hi-Z";
                Undo.RegisterCompleteObjectUndo(data, UndoName);
                var feature = ScriptableObject.CreateInstance<InstanceOcclusionRendererFeature>();
                feature.name = "Looga Temporal Hi-Z";
                Undo.RegisterCreatedObjectUndo(feature, UndoName);
                if (AssetDatabase.Contains(data))
                {
                    AssetDatabase.AddObjectToAsset(feature, data);
                }
                data.rendererFeatures.Add(feature);
                data.SetDirty();
                EditorUtility.SetDirty(data);
                if (AssetDatabase.Contains(data))
                {
                    AssetDatabase.SaveAssetIfDirty(data);
                }
            }
        }
    }
}
