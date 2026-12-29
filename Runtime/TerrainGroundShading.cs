using System;
using System.Collections.Generic;
using LoogaSoft.Instancing;
using LoogaSoft.VirtualGeometry;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// Shades the ground near the camera in compute, so pixels that look alike share one shading.
    /// The G-buffer draw of a tile only marks the pixels that no virtual texture page serves (LoogaGroundMark.hlsl).
    /// LoogaGroundPixels.compute then lists the pixels that shade, and LoogaGroundShade.compute writes the G-buffer.
    /// The rule is the shared shading of the virtual geometry (VgCameraRenderer.SharedShadingContrast).
    /// </summary>
    public sealed class TerrainGroundShading
    {
        /// <summary>
        /// True (default): the near ground shades in compute. False: each pixel shades in the G-buffer draw.
        /// Graphics option "Shared Ground Shading".
        /// </summary>
        public static bool Enabled { get; set; } = true;

        /// <summary>
        /// The most pixels of a 2 x 2 block that share one shading. 4 = default, 1 = each pixel shades.
        /// Cameras without the Looga temporal antialiasing never share.
        /// </summary>
        public static int PixelsPerShade { get; set; } = 4;

        /// <summary>
        /// The distance in meters to the tiles whose pixels shade in compute. A pixel of a farther tile without a page of the virtual
        /// texture shades in the draw.
        /// </summary>
        public static float TileDistance { get; set; } = 256f;

        // These values are the same as in LoogaGroundMark.hlsl. Slot 0 is no tile.
        private const int Slots = 32;
        private const int ListDataWords = 96;
        private const int ArgumentWords = Slots * 3;

        private static readonly Dictionary<Camera, TerrainGroundShading> Cameras = new();
        private static readonly List<Camera> DestroyedCameras = new();
        private static readonly ProfilingSampler PixelsSampler = new("Looga Ground Pixels");
        private static readonly ProfilingSampler SurfaceSampler = new("Looga Ground Surface");
        private static readonly int MarksId = Shader.PropertyToID("_LoogaGroundMarks");
        private static readonly int SlotId = Shader.PropertyToID("_LoogaGroundSlot");
        private static readonly int SizeId = Shader.PropertyToID("_GroundSize");
        private static readonly int ShareId = Shader.PropertyToID("_GroundShare");
        private static readonly int RayOriginId = Shader.PropertyToID("_GroundRayOrigin");
        private static readonly int RayRightId = Shader.PropertyToID("_GroundRayRight");
        private static readonly int RayDownId = Shader.PropertyToID("_GroundRayDown");
        private static readonly int CameraId = Shader.PropertyToID("_GroundCamera");
        private static readonly int PreviousViewProjectionId = Shader.PropertyToID("_GroundPreviousViewProj");
        private static readonly int GBuffer0Id = Shader.PropertyToID("_GroundGBuffer0");
        private static readonly int GBuffer1Id = Shader.PropertyToID("_GroundGBuffer1");
        private static readonly int DepthId = Shader.PropertyToID("_GroundDepth");
        private static readonly int PictureId = Shader.PropertyToID("_GroundPicture");
        private static readonly int ExposureId = Shader.PropertyToID("_GroundExposure");
        private static readonly int PixelsId = Shader.PropertyToID("_GroundPixels");
        private static readonly int PixelsReadId = Shader.PropertyToID("_GroundPixelsRead");
        private static readonly int ListDataId = Shader.PropertyToID("_GroundListData");
        private static readonly int ListDataReadId = Shader.PropertyToID("_GroundListDataRead");
        private static readonly int ListId = Shader.PropertyToID("_GroundList");
        private static readonly int ListReadId = Shader.PropertyToID("_GroundListRead");
        private static readonly int ArgumentsId = Shader.PropertyToID("_GroundArguments");
        private static readonly int TileSlotId = Shader.PropertyToID("_GroundTileSlot");
        private static readonly int[] TargetIds = Ids("_GroundTarget0", "_GroundTarget1", "_GroundTarget2", "_GroundTarget3");
        private static readonly int[] ProbeIds = Ids("unity_SHAr", "unity_SHAg", "unity_SHAb", "unity_SHBr", "unity_SHBg",
            "unity_SHBb", "unity_SHC");

        // A dispatch fails when a texture that it reads is not set. A draw takes a default texture.
        // The material values of the tile (LoogaTerrainSurfaceInput.hlsl).
        private static readonly int[] MaterialArrays = Ids("_LoogaAlbedoArray", "_LoogaNormalArray", "_LoogaMaskArray");
        private static readonly int[] MaterialNoises = Ids("_LoogaDetailNoiseTex", "_LoogaDistanceNoiseTex");
        private static readonly int[] MaterialNormals = Ids("_LoogaNormalNoiseTex1", "_LoogaNormalNoiseTex2",
            "_LoogaNormalNoiseTex3");
        private static readonly int LayerPropertiesId = Shader.PropertyToID("_LoogaLayerProps");
        // The values of the property block of the tile (TerrainRenderer.BindSource and the surface binding).
        private static readonly int ControlPackedId = Shader.PropertyToID("_LoogaControlPacked");
        private static readonly int ControlCountId = Shader.PropertyToID("_LoogaControlCount");
        private static readonly int DebugId = Shader.PropertyToID("_LoogaSurfaceDebug");
        private static readonly int[] TileTextures = Ids("_LoogaHeightmap", "_LoogaSurfaceFields", "_LoogaControlIndex",
            "_LoogaControlWeight");
        private static readonly int[] TileVectors = Ids("_LoogaOrigin", "_LoogaSize", "_LoogaHeightInfo",
            "_LoogaControlTexelSize", "_LoogaTerrainSize", "_LoogaControlPacked");
        // The globals that their owners set only while a feature is on.
        private static readonly int[] Globals2D = Ids("_LoogaCanopyGround0", "_LoogaCanopyGround1", "_LoogaWorldColorMap",
            "_LoogaWorldColorTileIndex", "_LoogaGroundCoverMap", "_LoogaGroundCoverCanopy", "_LoogaRegionColorMap",
            "_LoogaRegionColorWeight", "_LoogaSwashShoreMap", "_LoogaSwashWaveMap");
        private static readonly int[] Globals3D = Ids("_LoogaRadianceLobe0", "_LoogaRadianceLobe1",
            "_LoogaRadianceDirection0", "_LoogaRadianceDirection1", "_LoogaSkyVisibilityVolume", "_LoogaCanopyVisibility0",
            "_LoogaCanopyVisibility1");
        private static readonly int GlobalArrayId = Shader.PropertyToID("_LoogaWorldColorTiles");

        private static ComputeShader s_pixels;
        private static ComputeShader s_surface;
        private static int s_clearKernel;
        private static int s_shareKernel;
        private static int s_prepareKernel;
        private static int s_listKernel;
        private static int s_surfaceKernel;
        private static LocalKeyword[] s_keywords;
        private static Texture2DArray s_blackArray;
        private static Texture3D s_blackVolume;
        private static GraphicsBuffer s_noExposure;

        // A tile of the frame. Its slot is its list index + 1.
        private readonly struct Tile
        {
            public readonly Material Material;
            public readonly MaterialPropertyBlock Properties;

            public Tile(Material material, MaterialPropertyBlock properties)
            {
                Material = material;
                Properties = properties;
            }
        }

        private readonly List<Tile> _tiles = new();
        private readonly MarkPass _markPass;
        private readonly ShadePass _shadePass;
        private readonly Vector4[] _probe = new Vector4[7];
        // The mark pass sets it when the draws of this render mark their pixels.
        private bool _marks;

        private TerrainGroundShading()
        {
            _markPass = new MarkPass(this);
            _shadePass = new ShadePass(this);
        }

        #region Camera
        /// <summary>Starts the frame of a camera. Null when the camera shades its ground in the draws.</summary>
        internal static TerrainGroundShading Begin(Camera camera)
        {
            if (!Enabled || camera.orthographic || camera.cameraType is not (CameraType.Game or CameraType.SceneView))
            {
                return null;
            }
            if (!Load() || !VgGBufferAccess.KernelsSupported) return null;

            ReleaseDestroyedCameras();
            if (!Cameras.TryGetValue(camera, out TerrainGroundShading shading))
            {
                shading = new TerrainGroundShading();
                Cameras.Add(camera, shading);
            }
            shading._tiles.Clear();
            return shading;
        }

        /// <summary>Gives a tile its slot before its draw. shading: null writes slot 0, so the draw shades the tile.</summary>
        internal static void AddTile(TerrainGroundShading shading, Camera camera, Bounds bounds, Material material,
            MaterialPropertyBlock properties)
        {
            int slot = 0;
            if (shading != null && shading._tiles.Count < Slots - 1 &&
                bounds.SqrDistance(camera.transform.position) < TileDistance * TileDistance && CanShade(material, properties))
            {
                shading._tiles.Add(new Tile(material, properties));
                slot = shading._tiles.Count;
            }
            properties.SetInt(SlotId, slot);
        }

        /// <summary>Adds the passes of the camera after its tiles have their slots.</summary>
        internal void Enqueue(Camera camera)
        {
            _marks = false;
            if (_tiles.Count == 0) return;

            ScriptableRenderer renderer = camera.GetUniversalAdditionalCameraData().scriptableRenderer;
            renderer.EnqueuePass(_markPass);
            renderer.EnqueuePass(_shadePass);
        }

        /// <summary>Releases the shared resources when no terrain renders.</summary>
        internal static void Release()
        {
            Cameras.Clear();
            CoreUtils.Destroy(s_blackArray);
            CoreUtils.Destroy(s_blackVolume);
            s_noExposure?.Dispose();
            s_blackArray = null;
            s_blackVolume = null;
            s_noExposure = null;
            s_pixels = null;
            s_surface = null;
        }

        // The compute form reads the packed control maps only, and it has no debug views.
        private static bool CanShade(Material material, MaterialPropertyBlock properties)
        {
            return properties.HasVector(ControlPackedId) && properties.GetVector(ControlPackedId).x > 0f &&
                material.HasVector(DebugId) && material.GetVector(DebugId).x < 0.5f;
        }

        private static bool Load()
        {
            if (s_pixels == null || s_surface == null)
            {
                s_pixels = Resources.Load<ComputeShader>("LoogaGroundPixels");
                s_surface = Resources.Load<ComputeShader>("LoogaGroundShade");
                if (s_pixels == null || s_surface == null || !s_pixels.HasKernel("List") ||
                    !s_surface.HasKernel("ShadeGround"))
                {
                    return false;
                }
                s_clearKernel = s_pixels.FindKernel("Clear");
                s_shareKernel = s_pixels.FindKernel("Share");
                s_prepareKernel = s_pixels.FindKernel("Prepare");
                s_listKernel = s_pixels.FindKernel("List");
                s_surfaceKernel = s_surface.FindKernel("ShadeGround");
                var keywords = new List<LocalKeyword>();
                foreach (LocalKeyword keyword in s_surface.keywordSpace.keywords)
                {
                    // A global keyword keeps the global state.
                    if (!keyword.isOverridable) keywords.Add(keyword);
                }
                s_keywords = keywords.ToArray();
            }
            if (!s_pixels.IsSupported(s_clearKernel) || !s_pixels.IsSupported(s_shareKernel) ||
                !s_pixels.IsSupported(s_prepareKernel) || !s_pixels.IsSupported(s_listKernel) ||
                !s_surface.IsSupported(s_surfaceKernel))
            {
                return false;
            }
            if (s_blackArray == null)
            {
                s_blackArray = new Texture2DArray(1, 1, 1, TextureFormat.RGBA32, false)
                {
                    name = "Looga Ground Black Array", hideFlags = HideFlags.HideAndDontSave
                };
                s_blackArray.SetPixels(new[] { Color.clear }, 0);
                s_blackArray.Apply(false, true);
            }
            if (s_blackVolume == null)
            {
                s_blackVolume = new Texture3D(1, 1, 1, TextureFormat.RGBA32, false)
                {
                    name = "Looga Ground Black Volume", hideFlags = HideFlags.HideAndDontSave
                };
                s_blackVolume.SetPixel(0, 0, 0, Color.clear);
                s_blackVolume.Apply(false, true);
            }
            s_noExposure ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, 16) { name = "Looga Ground No Exposure" };
            return true;
        }

        private static void ReleaseDestroyedCameras()
        {
            DestroyedCameras.Clear();
            foreach (Camera camera in Cameras.Keys)
            {
                if (!camera)
                {
                    DestroyedCameras.Add(camera);
                }
            }
            foreach (Camera camera in DestroyedCameras)
            {
                Cameras.Remove(camera);
            }
        }

        private static int[] Ids(params string[] names)
        {
            return Array.ConvertAll(names, Shader.PropertyToID);
        }
        #endregion

        #region Recording
        private sealed class PassData
        {
            public TerrainGroundShading Owner;
            public readonly TextureHandle[] GBuffer = new TextureHandle[VgGBufferAccess.Targets];
            public TextureHandle Depth;
            public TextureHandle Pixels;
            public BufferHandle ListData;
            public BufferHandle List;
            public BufferHandle Arguments;
            public int Width;
            public int Height;
            public int PixelsPerShade;
            public Vector4 Share;
            public Vector4 RayOrigin;
            public Vector4 RayRight;
            public Vector4 RayDown;
            public Vector4 CameraPosition;
            public RTHandle Picture;
            public GraphicsBuffer Exposure;
            public Matrix4x4 PreviousViewProjection;
        }

        // Turns the marks on for the G-buffer draws when compute can write the targets of this camera.
        private sealed class MarkPass : ScriptableRenderPass
        {
            private readonly TerrainGroundShading _owner;

            public MarkPass(TerrainGroundShading owner)
            {
                _owner = owner;
                renderPassEvent = RenderPassEvent.BeforeRenderingGbuffer;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                _owner._marks = resources.activeDepthTexture.IsValid() && VgGBufferAccess.MakeWritable(renderGraph, resources);
                if (!_owner._marks) return;

                using IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass("Looga Ground Marks", out PassData _);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData _, UnsafeGraphContext context) =>
                    context.cmd.SetGlobalInt(MarksId, 1));
            }
        }

        private sealed class ShadePass : ScriptableRenderPass
        {
            private readonly TerrainGroundShading _owner;

            public ShadePass(TerrainGroundShading owner)
            {
                _owner = owner;
                renderPassEvent = RenderPassEvent.AfterRenderingGbuffer;
            }

            public override void RecordRenderGraph(RenderGraph renderGraph, ContextContainer frameData)
            {
                if (!_owner._marks) return;

                UniversalResourceData resources = frameData.Get<UniversalResourceData>();
                UniversalCameraData cameraData = frameData.Get<UniversalCameraData>();
                using IUnsafeRenderGraphBuilder builder = renderGraph.AddUnsafePass("Looga Ground Shading", out PassData data);
                data.Owner = _owner;
                data.Width = cameraData.cameraTargetDescriptor.width;
                data.Height = cameraData.cameraTargetDescriptor.height;
                for (int index = 0; index < data.GBuffer.Length; index++)
                {
                    data.GBuffer[index] = resources.gBuffer[index];
                    builder.UseTexture(data.GBuffer[index], AccessFlags.ReadWrite);
                }
                data.Depth = resources.activeDepthTexture;
                builder.UseTexture(data.Depth, AccessFlags.Read);
                data.Pixels = builder.CreateTransientTexture(new TextureDesc(data.Width, data.Height)
                {
                    format = GraphicsFormat.R16_UInt, enableRandomWrite = true, name = "Looga Ground Pixels"
                });
                data.ListData = builder.CreateTransientBuffer(new BufferDesc(ListDataWords, 4, GraphicsBuffer.Target.Raw)
                {
                    name = "Looga Ground List Data"
                });
                data.List = builder.CreateTransientBuffer(new BufferDesc(data.Width * data.Height, 4, GraphicsBuffer.Target.Raw)
                {
                    name = "Looga Ground List"
                });
                data.Arguments = builder.CreateTransientBuffer(new BufferDesc(ArgumentWords, 4,
                    GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw)
                {
                    name = "Looga Ground Arguments"
                });
                SetView(data, cameraData);
                SetSharing(data, cameraData);
                builder.AllowPassCulling(false);
                builder.AllowGlobalStateModification(true);
                builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) =>
                    pass.Owner.Render(CommandBufferHelpers.GetNativeCommandBuffer(context.cmd), pass));
            }
        }

        // The rays through the pixels, with the jitter of the depth, from the projection values (more exact than an inverse).
        private static void SetView(PassData data, UniversalCameraData cameraData)
        {
            Matrix4x4 projection = GL.GetGPUProjectionMatrix(cameraData.GetProjectionMatrix(), true);
            Matrix4x4 toWorld = cameraData.GetViewMatrix().inverse;
            Vector3 origin = toWorld.MultiplyVector(new Vector3((projection.m02 - 1f) / projection.m00,
                (projection.m12 + 1f) / projection.m11, -1f));
            data.RayOrigin = origin;
            data.RayRight = toWorld.MultiplyVector(new Vector3(2f / (data.Width * projection.m00), 0f, 0f));
            data.RayDown = toWorld.MultiplyVector(new Vector3(0f, -2f / (data.Height * projection.m11), 0f));
            data.CameraPosition = toWorld.GetColumn(3);
        }

        // The pixels share only with the finished picture of the last frame, as in VgView.RecordSharing.
        private static void SetSharing(PassData data, UniversalCameraData cameraData)
        {
            Camera camera = cameraData.camera;
            bool shares = PixelsPerShade > 1 && LoogaPreviousPicture.HasPostProcessing(camera, cameraData.postProcessEnabled) &&
                camera.cameraType == CameraType.Game &&
                cameraData.antialiasing == AntialiasingMode.TemporalAntiAliasing;
            bool picture = LoogaPreviousPicture.TryGet(camera, out RTHandle color, out Matrix4x4 viewProjection,
                out GraphicsBuffer exposure, out int frame);
            shares = shares && picture && Time.renderedFrameCount - frame <= 1;
            data.PixelsPerShade = shares ? PixelsPerShade : 1;
            data.Picture = shares ? color : null;
            data.Exposure = shares ? exposure : s_noExposure;
            data.PreviousViewProjection = viewProjection;
            float slope = VgCameraRenderer.SharedShadingSlope * 2f * Mathf.Tan(camera.fieldOfView * 0.5f * Mathf.Deg2Rad) /
                data.Height;
            // The z and w values of _ZBufferParams.
            float near = 1f / camera.nearClipPlane;
            float far = 1f / camera.farClipPlane;
            data.Share = new Vector4(VgCameraRenderer.SharedShadingContrast / 255f, slope,
                SystemInfo.usesReversedZBuffer ? near - far : far - near, SystemInfo.usesReversedZBuffer ? far : near);
        }
        #endregion

        #region Rendering
        private void Render(CommandBuffer cmd, PassData pass)
        {
            cmd.SetGlobalInt(MarksId, 0);
            using (new ProfilingScope(cmd, PixelsSampler))
            {
                ListPixels(cmd, pass);
            }
            using (new ProfilingScope(cmd, SurfaceSampler))
            {
                SetAmbientProbe();
                // Each pixel is in the list of one tile, and no tile reads what another tile writes.
                LoogaGpuOverlap.Begin(cmd);
                for (int index = 0; index < _tiles.Count; index++)
                {
                    ShadeTile(cmd, pass, _tiles[index], index + 1);
                }
                LoogaGpuOverlap.End(cmd);
            }
        }

        private static void ListPixels(CommandBuffer cmd, PassData pass)
        {
            cmd.SetComputeBufferParam(s_pixels, s_clearKernel, ListDataId, pass.ListData);
            cmd.DispatchCompute(s_pixels, s_clearKernel, 2, 1, 1);

            cmd.SetComputeIntParams(s_pixels, SizeId, pass.Width, pass.Height, pass.PixelsPerShade, Time.frameCount);
            cmd.SetComputeVectorParam(s_pixels, ShareId, pass.Share);
            cmd.SetComputeVectorParam(s_pixels, CameraId, pass.CameraPosition);
            cmd.SetComputeMatrixParam(s_pixels, PreviousViewProjectionId, pass.PreviousViewProjection);
            SetRays(cmd, s_pixels, pass);
            cmd.SetComputeTextureParam(s_pixels, s_shareKernel, GBuffer0Id, pass.GBuffer[0]);
            cmd.SetComputeTextureParam(s_pixels, s_shareKernel, GBuffer1Id, pass.GBuffer[1]);
            cmd.SetComputeTextureParam(s_pixels, s_shareKernel, DepthId, pass.Depth, 0, RenderTextureSubElement.Depth);
            cmd.SetComputeTextureParam(s_pixels, s_shareKernel, PictureId,
                pass.Picture != null ? pass.Picture : (RenderTargetIdentifier)Texture2D.blackTexture);
            cmd.SetComputeBufferParam(s_pixels, s_shareKernel, ExposureId, pass.Exposure);
            cmd.SetComputeTextureParam(s_pixels, s_shareKernel, PixelsId, pass.Pixels);
            cmd.SetComputeBufferParam(s_pixels, s_shareKernel, ListDataId, pass.ListData);
            cmd.DispatchCompute(s_pixels, s_shareKernel, (pass.Width + 15) / 16, (pass.Height + 15) / 16, 1);

            cmd.SetComputeBufferParam(s_pixels, s_prepareKernel, ListDataId, pass.ListData);
            cmd.SetComputeBufferParam(s_pixels, s_prepareKernel, ArgumentsId, pass.Arguments);
            cmd.DispatchCompute(s_pixels, s_prepareKernel, 1, 1, 1);

            cmd.SetComputeTextureParam(s_pixels, s_listKernel, PixelsReadId, pass.Pixels);
            cmd.SetComputeBufferParam(s_pixels, s_listKernel, ListDataId, pass.ListData);
            cmd.SetComputeBufferParam(s_pixels, s_listKernel, ListId, pass.List);
            cmd.DispatchCompute(s_pixels, s_listKernel, (pass.Width + 7) / 8, (pass.Height + 7) / 8, 1);
        }

        private void ShadeTile(CommandBuffer cmd, PassData pass, Tile tile, int slot)
        {
            // The renderer of the tile can release its material between the submission and this pass.
            if (!tile.Material) return;

            BindMaterial(cmd, tile.Material);
            BindTile(cmd, tile.Properties);
            BindGlobals(cmd);
            for (int index = 0; index < ProbeIds.Length; index++)
            {
                cmd.SetComputeVectorParam(s_surface, ProbeIds[index], _probe[index]);
            }
            SetRays(cmd, s_surface, pass);
            cmd.SetComputeIntParams(s_surface, TileSlotId, slot, 0, 0, 0);
            cmd.SetComputeTextureParam(s_surface, s_surfaceKernel, DepthId, pass.Depth, 0, RenderTextureSubElement.Depth);
            cmd.SetComputeTextureParam(s_surface, s_surfaceKernel, PixelsReadId, pass.Pixels);
            cmd.SetComputeBufferParam(s_surface, s_surfaceKernel, ListDataReadId, pass.ListData);
            cmd.SetComputeBufferParam(s_surface, s_surfaceKernel, ListReadId, pass.List);
            for (int index = 0; index < TargetIds.Length; index++)
            {
                cmd.SetComputeTextureParam(s_surface, s_surfaceKernel, TargetIds[index], pass.GBuffer[index]);
            }
            cmd.DispatchCompute(s_surface, s_surfaceKernel, pass.Arguments, (uint)(slot * 12));
        }

        private static void BindMaterial(CommandBuffer cmd, Material material)
        {
            cmd.SetComputeParamsFromMaterial(s_surface, s_surfaceKernel, material);
            foreach (int id in MaterialArrays)
            {
                BindDefault(cmd, material, id, s_blackArray);
            }
            foreach (int id in MaterialNoises)
            {
                BindDefault(cmd, material, id, Texture2D.grayTexture);
            }
            foreach (int id in MaterialNormals)
            {
                BindDefault(cmd, material, id, Texture2D.normalTexture);
            }
            BindDefault(cmd, material, LayerPropertiesId, Texture2D.blackTexture);
            foreach (LocalKeyword keyword in s_keywords)
            {
                cmd.SetKeyword(s_surface, keyword, material.IsKeywordEnabled(keyword.name));
            }
        }

        private static void BindDefault(CommandBuffer cmd, Material material, int id, Texture fallback)
        {
            if (material.HasTexture(id) && material.GetTexture(id) != null) return;

            cmd.SetComputeTextureParam(s_surface, s_surfaceKernel, id, fallback);
        }

        private static void BindTile(CommandBuffer cmd, MaterialPropertyBlock properties)
        {
            foreach (int id in TileTextures)
            {
                Texture texture = properties.HasTexture(id) ? properties.GetTexture(id) : null;
                cmd.SetComputeTextureParam(s_surface, s_surfaceKernel, id, texture != null ? texture : Texture2D.grayTexture);
            }
            foreach (int id in TileVectors)
            {
                cmd.SetComputeVectorParam(s_surface, id, properties.HasVector(id) ? properties.GetVector(id) : Vector4.zero);
            }
            cmd.SetComputeFloatParam(s_surface, ControlCountId, properties.GetFloat(ControlCountId));
        }

        // A value that a dispatch sets stays on the compute shader and hides the global value. So each dispatch sets all of them.
        private static void BindGlobals(CommandBuffer cmd)
        {
            foreach (int id in Globals2D)
            {
                BindGlobal(cmd, id, Texture2D.blackTexture);
            }
            foreach (int id in Globals3D)
            {
                BindGlobal(cmd, id, s_blackVolume);
            }
            BindGlobal(cmd, GlobalArrayId, s_blackArray);
        }

        private static void BindGlobal(CommandBuffer cmd, int id, Texture fallback)
        {
            Texture texture = Shader.GetGlobalTexture(id);
            bool valid = texture != null && texture.dimension == fallback.dimension;
            cmd.SetComputeTextureParam(s_surface, s_surfaceKernel, id, valid ? texture : fallback);
        }

        private static void SetRays(CommandBuffer cmd, ComputeShader compute, PassData pass)
        {
            cmd.SetComputeVectorParam(compute, RayOriginId, pass.RayOrigin);
            cmd.SetComputeVectorParam(compute, RayRightId, pass.RayRight);
            cmd.SetComputeVectorParam(compute, RayDownId, pass.RayDown);
        }

        // The terrain draws have the ambient probe as their light probe. A dispatch has no light probe values of its own.
        private void SetAmbientProbe()
        {
            SphericalHarmonicsL2 sh = RenderSettings.ambientProbe;
            for (int channel = 0; channel < 3; channel++)
            {
                _probe[channel] = new Vector4(sh[channel, 3], sh[channel, 1], sh[channel, 2], sh[channel, 0] - sh[channel, 6]);
                _probe[3 + channel] = new Vector4(sh[channel, 4], sh[channel, 5], sh[channel, 6] * 3f, sh[channel, 7]);
            }
            _probe[6] = new Vector4(sh[0, 8], sh[1, 8], sh[2, 8], 1f);
        }
        #endregion
    }
}
