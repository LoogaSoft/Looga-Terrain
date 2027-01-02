using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>Draws the color of <see cref="StampFlash"/> over the finished picture of a camera.</summary>
    internal sealed class StampFlashPass : ScriptableRenderPass
    {
        private sealed class PassData
        {
            internal StampFlashPass Pass;
            internal TextureHandle Color;
            internal TextureHandle Depth;
            internal Matrix4x4 ViewProjection;
            internal Vector3 CameraPosition;
            internal float Opacity;
        }

        private static readonly int DepthId = Shader.PropertyToID("_FlashDepth");
        private static readonly int ScreenRectId = Shader.PropertyToID("_FlashScreenRect");
        private static readonly int ScreenToWorldId = Shader.PropertyToID("_FlashScreenToWorld");
        private static readonly int CameraPositionId = Shader.PropertyToID("_FlashCameraPosition");
        private static readonly int OpacityId = Shader.PropertyToID("_FlashOpacity");
        private static readonly int FlipId = Shader.PropertyToID("_FlashFlip");

        private readonly Material _material;
        private readonly List<StampFlash.Piece> _pieces;

        internal float Opacity { get; set; }

        internal StampFlashPass(Material material, List<StampFlash.Piece> pieces)
        {
            _material = material;
            _pieces = pieces;
            // After the exposure and the tone mapping, so the color is the same in each scene.
            renderPassEvent = RenderPassEvent.AfterRenderingPostProcessing + 10;
            requiresIntermediateTexture = true;
            ConfigureInput(ScriptableRenderPassInput.Depth);
        }

        public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
        {
            UniversalResourceData resources = frameData.Get<UniversalResourceData>();
            TextureHandle color = resources.activeColorTexture;
            TextureHandle depth = resources.cameraDepthTexture;
            if (!color.IsValid() || !depth.IsValid()) return;

            UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
            // Positions relative to the camera keep their precision far from the world origin.
            Matrix4x4 view = cameraData.GetViewMatrix();
            Vector3 cameraPosition = view.inverse.GetColumn(3);
            view.SetColumn(3, new Vector4(0f, 0f, 0f, 1f));
            using (IRasterRenderGraphBuilder builder =
                   renderGraph.AddRasterRenderPass("Looga Stamp Flash", out PassData data))
            {
                data.Pass = this;
                data.Color = color;
                data.Depth = depth;
                data.ViewProjection = GL.GetGPUProjectionMatrix(cameraData.GetProjectionMatrix(), false) * view;
                data.CameraPosition = cameraPosition;
                data.Opacity = Opacity;
                builder.UseTexture(depth, AccessFlags.Read);
                builder.SetRenderAttachment(color, 0, AccessFlags.ReadWrite);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc((PassData pass, RasterGraphContext context) => pass.Pass.Draw(pass, context));
            }
        }

        private void Draw(PassData data, RasterGraphContext context)
        {
            // A render texture is upside down where the texture origin is at the top, and the screen is not.
            bool isFlipped = SystemInfo.graphicsUVStartsAtTop;
#if UNITY_6000_7_OR_NEWER
            isFlipped = context.GetTextureUVOrigin(data.Color) == TextureUVOrigin.BottomLeft && isFlipped;
#endif
            Matrix4x4 screenToWorld = data.ViewProjection.inverse;
            foreach (StampFlash.Piece piece in _pieces)
            {
                if (!TryGetScreenRect(piece.Bounds, data.ViewProjection, data.CameraPosition, out Vector4 rect)) continue;

                MaterialPropertyBlock values = piece.Values;
                values.SetVector(ScreenRectId, rect);
                values.SetMatrix(ScreenToWorldId, screenToWorld);
                values.SetVector(CameraPositionId, data.CameraPosition);
                values.SetFloat(OpacityId, data.Opacity);
                values.SetFloat(FlipId, isFlipped ? -1f : 1f);
                values.SetTexture(DepthId, (RTHandle)data.Depth);
                context.cmd.DrawProcedural(Matrix4x4.identity, _material, 0, MeshTopology.Triangles, 6, 1, values);
            }
        }

        /// <summary>The part of the screen that a box can cover, from -1 to 1: x and y minimum, x and y maximum.</summary>
        /// <returns>False when the box is not on the screen.</returns>
        internal static bool TryGetScreenRect(Bounds box, Matrix4x4 viewProjection, Vector3 cameraPosition, out Vector4 rect)
        {
            const float nearest = 0.01f;
            var min = new Vector2(float.MaxValue, float.MaxValue);
            var max = new Vector2(float.MinValue, float.MinValue);
            int behind = 0;
            for (int corner = 0; corner < 8; corner++)
            {
                var side = new Vector3((corner & 1) * 2 - 1, (corner & 2) - 1, (corner >> 2) * 2 - 1);
                Vector3 position = box.center + Vector3.Scale(box.extents, side) - cameraPosition;
                Vector4 clip = viewProjection * new Vector4(position.x, position.y, position.z, 1f);
                if (clip.w < nearest)
                {
                    behind++;
                    continue;
                }
                Vector2 screen = new Vector2(clip.x, clip.y) / clip.w;
                min = Vector2.Min(min, screen);
                max = Vector2.Max(max, screen);
            }
            // A box that reaches behind the camera can cover the whole screen.
            rect = new Vector4(-1f, -1f, 1f, 1f);
            if (behind > 0) return behind < 8;

            min = Vector2.Max(min, -Vector2.one);
            max = Vector2.Min(max, Vector2.one);
            rect = new Vector4(min.x, min.y, max.x, max.y);
            return min.x < max.x && min.y < max.y;
        }
    }
}
