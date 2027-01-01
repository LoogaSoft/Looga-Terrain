using LoogaSoft.Instancing;
using UnityEngine;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain
{
    public sealed partial class TerrainRenderer
    {
        private static bool _occlusionCulling = true;

        /// <summary>
        /// True when terrain patches behind hills do not draw in game cameras. Turn it off only for debugging and
        /// measurements. The editor does not save it.
        /// </summary>
        public static bool OcclusionCulling
        {
            get => _occlusionCulling;
            set
            {
                if (_occlusionCulling == value) return;

                _occlusionCulling = value;
                TerrainOcclusion.Stop();
                if (Active.Count > 0)
                {
                    TerrainOcclusion.Start();
                }
            }
        }

        // Material holes can differ from TerrainData holes. Unknown depth contracts retain their normal material passes.
        internal bool SupportsNativeDepth => ActiveSurfaceMaterial
            && InstanceShaderInspection.GetTag(ActiveSurfaceMaterial, "LoogaTerrainDepth") == "NativeHeightsAndHoles";

        internal void DrawOccluders(Camera camera, CommandBuffer commands, Material material)
        {
            if (!SupportsNativeDepth || !_cameras.TryGetValue(camera, out CameraBuffers buffers) || ClassifyBounds(_bounds) < 0) return;
            commands.DrawMeshInstancedIndirect(_mesh, 0, material, 0, buffers.VisibleArguments,
                buffers.ArgumentIndex * GraphicsBuffer.IndirectDrawIndexedArgs.size, buffers.VisibleProperties);
        }

        internal static void CullOccluded(Camera camera, CommandBuffer commands, Texture depth, Matrix4x4 projection,
            int width, int height, int levels, float bias, bool measure, int sampleId)
        {
            if (!_cameraCommands.TryGetValue(camera, out SelectionCommands selection)) return;
            selection.CullDepth(commands, depth, projection, width, height, levels, bias, measure, sampleId);
        }
    }
}
