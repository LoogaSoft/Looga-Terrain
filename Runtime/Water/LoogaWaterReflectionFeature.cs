using LoogaSoft.GlobalIllumination;
using LoogaSoft.Instancing;
using LoogaSoft.Shadows;
using LoogaSoft.SunRays;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Profiling;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.RendererUtils;
using UnityEngine.Rendering.Universal;

namespace LoogaSoft.Terrain.Water
{
    /// <summary>
    /// Gives the Looga water shader screen-space reflections. After the opaque objects the feature builds a
    /// closest-depth pyramid and a color pyramid. As in Unreal, the color is the anti-aliased color of the previous
    /// frame (the temporal anti-aliasing history), moved to the current frame with the camera motion. Then a pass of
    /// its own (as in Unreal and KWS) draws the depth of the water surfaces and traces one flat-mirror reflection ray
    /// for each half-resolution texel of water into a reflection texture with mip levels. The water shader reads that
    /// texture at its screen position moved by the ripples. Where nothing is hit, the water uses the reflection probes
    /// and the sky. It also draws the soft depth
    /// (_LoogaSoftDepth): the depth of passes with the LightMode tag LoogaSoftDepth, such as the jets of a fall sheet
    /// (Looga/Water fall mode), before the transparent objects. Looga/Water Mist fades out in front of it. With Surface
    /// Depth on, the transparent objects after the water read a camera depth texture with the water surfaces in it,
    /// for example a height fog overlay, which otherwise fogs the water by the distance to the ground under it.
    /// </summary>
    public sealed class LoogaWaterReflectionFeature : ScriptableRendererFeature
    {
        // CommandBuffer.SetComputeIntParams with separate values allocates an array for each call (each pass, each
        // frame). The command buffer copies the values, so one array serves every call (all are int4 variables).
        private static readonly int[] Ints4 = new int[4];

        private static void SetInts(CommandBuffer cmd, ComputeShader shader, int id, int x, int y, int z, int w)
        {
            Ints4[0] = x;
            Ints4[1] = y;
            Ints4[2] = z;
            Ints4[3] = w;
            cmd.SetComputeIntParams(shader, id, Ints4);
        }

        private const string ComputeName = "LoogaWaterDepthPyramid";
        private const string ColorComputeName = "LoogaWaterReflectionColor";
        private const string TraceComputeName = "LoogaWaterReflectionTrace";
        private const string RaysComputeName = "LoogaWaterReflectionRays";
        private const string GateComputeName = "LoogaWaterReflectionGate";
        // Entries of the group counts (LoogaWaterReflectionGate.compute): entry n is for 1 / 2^(n + 1) of the camera size.
        private const int GroupLevels = 8;
        // Mip levels of the reflection texture (level 0 = half the camera resolution).
        private const int ReflectionLevels = 5;
        // Level 0 has half the camera resolution. Level 4 (1/32) is wider than any water reflection cone needs.
        private const int ColorLevels = 5;
        // Level 0 is the camera depth texture. Coarser levels than 7 skip too much detail and save few steps.
        private const int MaximumLevels = 8;

        private static readonly int PyramidId = Shader.PropertyToID("_LoogaWaterHiZ");
        private static readonly int PyramidSizeId = Shader.PropertyToID("_LoogaWaterHiZSize");
        private static readonly int ReflectionId = Shader.PropertyToID("_LoogaWaterReflection");
        private static readonly int ColorId = Shader.PropertyToID("_LoogaWaterReflectionColor");
        private static readonly int ColorParamsId = Shader.PropertyToID("_LoogaWaterReflectionColorParams");
        private static readonly int HistoryId = Shader.PropertyToID("_History");
        private static readonly int OpaqueId = Shader.PropertyToID("_Opaque");
        private static readonly int DepthId = Shader.PropertyToID("_Depth");
        private static readonly int InverseViewProjectionId = Shader.PropertyToID("_InverseViewProjection");
        private static readonly int PreviousViewProjectionId = Shader.PropertyToID("_PreviousViewProjection");
        private static readonly int ColorSizeId = Shader.PropertyToID("_ColorSize");
        private static readonly int HistoryValidId = Shader.PropertyToID("_HistoryValid");
        private static readonly int SourceId = Shader.PropertyToID("_Source");
        private static readonly int DestinationId = Shader.PropertyToID("_Destination");
        private static readonly int ReductionSizeId = Shader.PropertyToID("_ReductionSize");
        private static readonly int SourceMipId = Shader.PropertyToID("_SourceMip");
        private static readonly int ReversedId = Shader.PropertyToID("_Reversed");
        private static readonly int SoftDepthId = Shader.PropertyToID("_LoogaSoftDepth");
        private static readonly int SoftDepthOnId = Shader.PropertyToID("_LoogaSoftDepthOn");
        private static readonly int CameraDepthId = Shader.PropertyToID("_CameraDepthTexture");
        private static readonly int OpaqueDepthId = Shader.PropertyToID("_LoogaOpaqueDepth");
        private static readonly int OpaqueDepthOnId = Shader.PropertyToID("_LoogaOpaqueDepthOn");
        private static readonly int ScreenReflectionId = Shader.PropertyToID("_LoogaWaterSsr");
        private static readonly int ScreenReflectionParamsId = Shader.PropertyToID("_LoogaWaterSsrParams");
        private static readonly int ReflectionDepthPassId = Shader.PropertyToID("_LoogaWaterReflectionDepthPass");
        private static readonly int MergedDepthPassId = Shader.PropertyToID("_LoogaWaterMergedDepthPass");
        private static readonly int WaterDepthId = Shader.PropertyToID("_WaterDepth");
        private static readonly int SceneDepthId = Shader.PropertyToID("_SceneDepth");
        private static readonly int HiZId = Shader.PropertyToID("_HiZ");
        private static readonly int TraceColorId = Shader.PropertyToID("_Color");
        private static readonly int ViewProjectionId = Shader.PropertyToID("_ViewProjection");
        private static readonly int ViewId = Shader.PropertyToID("_View");
        private static readonly int CameraPositionId = Shader.PropertyToID("_CameraPosition");
        private static readonly int ProjectionTermsId = Shader.PropertyToID("_ProjectionTerms");
        private static readonly int HiZSizeId = Shader.PropertyToID("_HiZSize");
        private static readonly int TraceId = Shader.PropertyToID("_Trace");
        private static readonly int ColorLevelsId = Shader.PropertyToID("_ColorLevels");
        private static readonly int SizeId = Shader.PropertyToID("_Size");
        private static readonly int MotionId = Shader.PropertyToID("_Motion");
        private static readonly int MotionInputId = Shader.PropertyToID("_MotionInput");
        private static readonly int CurrentId = Shader.PropertyToID("_Current");
        private static readonly int RaysFollowId = Shader.PropertyToID("_RaysFollow");
        private static readonly int TraceHistoryId = Shader.PropertyToID("_History");
        private static readonly int StableViewProjectionId = Shader.PropertyToID("_StableViewProjection");
        private static readonly int TemporalId = Shader.PropertyToID("_Temporal");
        // Share of the last frame in the resolved reflection (Unreal uses about this much for its SSR).
        private const float HistoryWeight = 0.9f;
        private const string SurfaceDepthShaderName = "LoogaWaterSurfaceDepth";
        private const string OceanVisibilityName = "LoogaOceanVisibility";

        [Tooltip("Compute shader that builds the depth pyramid. Empty = the package shader.")]
        [SerializeField] private ComputeShader _depthPyramid;
        [Tooltip("Compute shader that builds the reflection color pyramid. Empty = the package shader.")]
        [SerializeField] private ComputeShader _colorPyramid;
        [Tooltip("Compute shader that traces the reflection texture. Empty = the package shader.")]
        [SerializeField] private ComputeShader _reflectionTrace;

        [Header("Screen-Space Reflections")]
        [Tooltip("Off = the water reflects only the reflection probes and the sky.")]
        [GraphicsOptionField("looga.water-reflections")]
        [SerializeField] private bool _screenSpaceReflections = true;
        [Tooltip("Maximum trace steps for each water pixel. More steps find more far hits and cost more.")]
        [SerializeField, Range(8, 128)] private int _maximumSteps = 32;
        [Tooltip("Depth behind a surface that still counts as a hit, in meters. 1 % of the distance adds to it. " +
                 "Larger = fewer gaps, more smear behind thin objects.")]
        [SerializeField, Min(0.01f)] private float _thickness = 1.5f;
        [Tooltip("Share of the screen at each edge where the reflection fades into the probe reflection.")]
        [SerializeField, Range(0.01f, 0.5f)] private float _edgeFade = 0.08f;
        [Tooltip("Maximum length of a reflection ray, in meters.")]
        [SerializeField, Min(1)] private float _maximumDistance = 2000;
        [Tooltip("The reflection reads the anti-aliased color of the previous frame (temporal anti-aliasing " +
                 "history), as in Unreal. Off, or without temporal anti-aliasing, it reads the opaque color of the " +
                 "current frame, which has jagged edges.")]
        [SerializeField] private bool _antiAliasedColor = true;

        [Header("Surface Depth")]
        [Tooltip("The transparent objects after the water read a camera depth texture with the water surfaces in it, " +
                 "for example a height fog overlay. Off = they read the depth of the opaque objects, so they treat " +
                 "the water as the ground under it.")]
        [SerializeField] private bool _surfaceDepth;

        private WaterDepthPass _waterDepthPass;
        private PyramidPass _pyramidPass;
        private ColorPass _colorPass;
        private TracePass _tracePass;
        private SoftDepthPass _softDepthPass;
        private SurfaceDepthPass _surfaceDepthPass;
        private OceanVisibilityPass _oceanVisibilityPass;
        private Material _surfaceDepthMaterial;
        private ResetPass _resetPass;
        private TimingPass _timingBegin;
        private TimingPass _timingEnd;

        /// <summary>Turns the screen-space reflections on or off for all cameras of this renderer.</summary>
        public bool ScreenSpaceReflections
        {
            get => _screenSpaceReflections;
            set => _screenSpaceReflections = value;
        }

        /// <summary>
        /// Replaces <see cref="ScreenSpaceReflections"/> of all features while it is set (a graphics option). It is not saved.
        /// </summary>
        public static bool? ScreenSpaceReflectionsOverride { get; set; }

        /// <summary>
        /// True (default): hardware rays find what the screen does not show, for example the trees above the picture. They need the global
        /// illumination of Looga Graphics Pro with hardware rays. False, or without it: the reflection probes and the sky fill these parts.
        /// </summary>
        public static bool HardwareRays { get; set; } = true;

        /// <summary>
        /// The reflection reads the anti-aliased color of the previous frame. Off = the opaque color of the current
        /// frame (both in the blurred pyramid).
        /// </summary>
        public bool AntiAliasedColor
        {
            get => _antiAliasedColor;
            set => _antiAliasedColor = value;
        }

        /// <summary>
        /// Diagnostics. Times all transparent objects of game cameras on the GPU in the sampler
        /// "Looga Water.Transparents". The URP transparent pass gives no GPU time of its own.
        /// </summary>
        public bool MeasureTransparents { get; set; }

        /// <summary>
        /// One draw of the water depth for the reflection trace and Surface Depth (default on). Off: two draws, as before
        /// (for comparisons). Needs blending on R32_SFloat render targets.
        /// </summary>
        public static bool MergeDepthDraws { get; set; } = true;

        /// <summary>
        /// True (default): the reflection does no work in a frame with almost no visible water (less than 1/65536 of the pixels). So little
        /// water reflects the probes and the sky.
        /// </summary>
        public static bool SkipHiddenWater { get; set; } = true;

        // The camera that starts to render, when this feature draws the water depth for the rays of the sun.
        private static Camera s_RayShadowCamera;
        private static bool? s_CalmDepthBlends;
        private static bool CalmDepthBlends => s_CalmDepthBlends ??=
            SystemInfo.IsFormatSupported(GraphicsFormat.R32_SFloat, GraphicsFormatUsage.Blend);

        static LoogaWaterReflectionFeature()
        {
            // The rays need the depth of the water surface. Without it, the water reads the shadow pages.
            LoogaShadowPageReaders.Add(static camera => s_RayShadowCamera != camera);
        }

        // The rays of the sun start at the surface depth, which has the waves and the falls.
        private bool DrawsRayDepth => _surfaceDepth && MergeDepthDraws && CalmDepthBlends && SystemInfo.supportsComputeShaders &&
            LoogaSunRays.Rays > 0 && LoogaSunRays.IsSupported;

        #region Built-in
        public override void OnCameraPreCull(ScriptableRenderer renderer, in CameraData cameraData)
        {
            s_RayShadowCamera = DrawsRayDepth && RequireSurfaceDepthMaterial() ? cameraData.camera : null;
        }

        public override void Create()
        {
            _waterDepthPass = new WaterDepthPass();
            _pyramidPass = new PyramidPass();
            _colorPass = new ColorPass();
            _tracePass = new TracePass();
            _softDepthPass = new SoftDepthPass();
            _surfaceDepthPass = new SurfaceDepthPass();
            _oceanVisibilityPass = new OceanVisibilityPass();
            _resetPass = new ResetPass();
            var sampler = CustomSampler.Create("Looga Water.Transparents", true);
            _timingBegin = new TimingPass(sampler, true);
            _timingEnd = new TimingPass(sampler, false);
        }

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            CameraType cameraType = renderingData.cameraData.cameraType;
            if (cameraType == CameraType.Preview || cameraType == CameraType.Reflection) return;

            // The reset pass runs for every camera, so no camera uses the pyramid of another camera.
            renderer.EnqueuePass(_resetPass);
            renderer.EnqueuePass(_softDepthPass);
            if (MeasureTransparents && cameraType == CameraType.Game)
            {
                renderer.EnqueuePass(_timingBegin);
                renderer.EnqueuePass(_timingEnd);
            }
            _resetPass.RestoreDepth = false;
            bool surfaceDepth = _surfaceDepth && RequireSurfaceDepthMaterial();
            bool drawsRayDepth = surfaceDepth && s_RayShadowCamera == renderingData.cameraData.camera;
            if (drawsRayDepth) EnqueueWaterDepth(renderer, true);
            ComputeShader shader = _depthPyramid ? _depthPyramid : Resources.Load<ComputeShader>(ComputeName);
            if ((ScreenSpaceReflectionsOverride ?? _screenSpaceReflections) && shader && SystemInfo.supportsComputeShaders)
            {
                _pyramidPass.Shader = shader;
                _pyramidPass.Settings = new Vector4(_maximumSteps, _thickness, _edgeFade, _maximumDistance);
                ComputeShader colorShader = _colorPyramid ? _colorPyramid :
                    Resources.Load<ComputeShader>(ColorComputeName);
                ComputeShader traceShader = _reflectionTrace ? _reflectionTrace :
                    Resources.Load<ComputeShader>(TraceComputeName);
                bool traces = colorShader && traceShader && RequireSurfaceDepthMaterial();
                // Before the pyramids: the visible water decides whether they have work.
                if (traces && !drawsRayDepth) EnqueueWaterDepth(renderer, surfaceDepth && MergeDepthDraws && CalmDepthBlends);
                renderer.EnqueuePass(_pyramidPass);
                if (traces)
                {
                    _colorPass.Shader = colorShader;
                    _colorPass.AntiAliasedColor = _antiAliasedColor;
                    renderer.EnqueuePass(_colorPass);
                    _tracePass.Shader = traceShader;
                    _tracePass.RaysShader = Resources.Load<ComputeShader>(RaysComputeName);
                    _tracePass.Settings = _pyramidPass.Settings;
                    renderer.EnqueuePass(_tracePass);
                }
            }
            // Before the surface depth, which puts the water into the camera depth texture.
            if (LoogaOceanWaves.PauseWhenHidden && !float.IsNaN(OceanVisibility.Level) && _oceanVisibilityPass.Load())
            {
                renderer.EnqueuePass(_oceanVisibilityPass);
            }
            // After the pyramid, which reads the opaque depth.
            if (surfaceDepth)
            {
                _surfaceDepthPass.Material = _surfaceDepthMaterial;
                _resetPass.RestoreDepth = true;
                renderer.EnqueuePass(_surfaceDepthPass);
            }
        }

        protected override void Dispose(bool disposing)
        {
            CoreUtils.Destroy(_surfaceDepthMaterial);
            _surfaceDepthMaterial = null;
            _oceanVisibilityPass?.Release();
        }
        #endregion

        private void EnqueueWaterDepth(ScriptableRenderer renderer, bool mergesSurfaceDepth)
        {
            _waterDepthPass.DepthMaterial = _surfaceDepthMaterial;
            _waterDepthPass.MergeSurfaceDepth = mergesSurfaceDepth;
            _waterDepthPass.GateShader = SkipHiddenWater ? Resources.Load<ComputeShader>(GateComputeName) : null;
            renderer.EnqueuePass(_waterDepthPass);
        }

        // groups: the group counts of WaterDepthPass. An invalid handle = the dispatch always runs. entry: 0 = half the camera size.
        private static void Dispatch(CommandBuffer cmd, ComputeShader shader, int kernel, BufferHandle groups, int entry, int width,
            int height)
        {
            if (groups.IsValid()) cmd.DispatchCompute(shader, kernel, (GraphicsBuffer)groups, (uint)(entry * 3 * sizeof(uint)));
            else cmd.DispatchCompute(shader, kernel, (width + 7) / 8, (height + 7) / 8, 1);
        }

        private bool RequireSurfaceDepthMaterial()
        {
            if (_surfaceDepthMaterial) return true;

            var shader = Resources.Load<Shader>(SurfaceDepthShaderName);
            if (!shader) return false;

            _surfaceDepthMaterial = CoreUtils.CreateEngineMaterial(shader);
            return _surfaceDepthMaterial;
        }

        // Draws the depth of the water surfaces over the opaque depth. Then it counts the pixels with water, and the count sets the size of
        // the dispatches of the other reflection passes in this frame. So they do nothing while the camera sees almost no water.
        private sealed class WaterDepthPass : ScriptableRenderPass
        {
            // One of 4 x 4 pixels.
            private const int GateStep = 4;
            // The reflection starts from this share of the tested pixels (about 130 pixels of the screen at 4K).
            private const int PixelsForOne = 65536;
            private static readonly ProfilingSampler GateSampler = new("Looga Water.Reflection Gate");
            private static readonly int WaterPixelsId = Shader.PropertyToID("_WaterPixels");
            private static readonly int GroupsId = Shader.PropertyToID("_Groups");
            private static readonly int GateId = Shader.PropertyToID("_Gate");

            internal Material DepthMaterial;
            internal ComputeShader GateShader;
            // Draw the water depth once for the trace and for Surface Depth (MergedSurfaceDepth).
            internal bool MergeSurfaceDepth;
            private readonly ShaderTagId _depthTag;

            public WaterDepthPass()
            {
                _depthTag = new ShaderTagId("LoogaWaterDepth");
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
                profilingSampler = new ProfilingSampler("Looga Water.Reflection Depth");
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                UniversalResourceData resources = frame.Get<UniversalResourceData>();
                UniversalCameraData camera = frame.Get<UniversalCameraData>();
                UniversalRenderingData rendering = frame.Get<UniversalRenderingData>();
                TextureHandle sceneDepth = resources.cameraDepthTexture;
                int width = camera.cameraTargetDescriptor.width;
                int height = camera.cameraTargetDescriptor.height;
                if (!sceneDepth.IsValid() || !DepthMaterial || width < 4 || height < 4) return;

                TextureDesc sceneDescription = graph.GetTextureDesc(sceneDepth);
                ReflectionFrameData shared = frame.GetOrCreate<ReflectionFrameData>();
                shared.WaterDepth = MergeSurfaceDepth && sceneDescription.width == width && sceneDescription.height == height
                    ? RecordMergedDepth(graph, frame, camera, rendering, sceneDepth, width, height)
                    : RecordWaterDepth(graph, camera, rendering, sceneDepth, width, height);
                // The surface depth also has the falls.
                TextureHandle surface = frame.Contains<MergedSurfaceDepth>() ? frame.Get<MergedSurfaceDepth>().Depth : TextureHandle.nullHandle;
                if (GateShader)
                {
                    shared.Groups = RecordGate(graph, camera, surface.IsValid() ? surface : shared.WaterDepth, sceneDepth, width, height);
                }
                LoogaSunRays.RecordSurface(graph, frame, surface, shared.Groups);
            }

            private BufferHandle RecordGate(RenderGraph graph, UniversalCameraData camera, TextureHandle waterDepth,
                TextureHandle sceneDepth, int width, int height)
            {
                BufferHandle groups = graph.CreateBuffer(new BufferDesc(GroupLevels * 3, sizeof(uint),
                    GraphicsBuffer.Target.IndirectArguments | GraphicsBuffer.Target.Raw) { name = "Looga Water Reflection Groups" });
                BufferHandle pixels = graph.CreateBuffer(new BufferDesc(1, sizeof(uint)) { name = "Looga Water Pixels" });
                using IUnsafeRenderGraphBuilder builder = graph.AddUnsafePass("Looga Water.Reflection Gate", out GateData data,
                    GateSampler);
                Matrix4x4 projection = GL.GetGPUProjectionMatrix(camera.GetProjectionMatrix(), true);
                data.Shader = GateShader;
                data.WaterDepth = waterDepth;
                data.SceneDepth = sceneDepth;
                data.Pixels = pixels;
                data.Groups = groups;
                data.Width = width;
                data.Height = height;
                data.ProjectionTerms = new Vector4(projection.m23, projection.m22);
                builder.UseTexture(waterDepth);
                builder.UseTexture(sceneDepth);
                builder.UseBuffer(pixels, AccessFlags.ReadWrite);
                builder.UseBuffer(groups, AccessFlags.Write);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (GateData pass, UnsafeGraphContext context) => Count(pass, context));
                return groups;
            }

            private static void Count(GateData pass, UnsafeGraphContext context)
            {
                CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                ComputeShader shader = pass.Shader;
                int tested = pass.Width / GateStep * (pass.Height / GateStep);
                SetInts(cmd, shader, GateId, pass.Width, pass.Height, GateStep, Mathf.Max(1, tested / PixelsForOne));
                cmd.SetComputeVectorParam(shader, ProjectionTermsId, pass.ProjectionTerms);
                int kernel = shader.FindKernel("Clear");
                cmd.SetComputeBufferParam(shader, kernel, WaterPixelsId, pass.Pixels);
                cmd.DispatchCompute(shader, kernel, 1, 1, 1);
                kernel = shader.FindKernel("Count");
                cmd.SetComputeTextureParam(shader, kernel, WaterDepthId, pass.WaterDepth);
                cmd.SetComputeTextureParam(shader, kernel, SceneDepthId, pass.SceneDepth);
                cmd.SetComputeBufferParam(shader, kernel, WaterPixelsId, pass.Pixels);
                int groupPixels = GateStep * 8;
                cmd.DispatchCompute(shader, kernel, (pass.Width + groupPixels - 1) / groupPixels,
                    (pass.Height + groupPixels - 1) / groupPixels, 1);
                kernel = shader.FindKernel("WriteGroups");
                cmd.SetComputeBufferParam(shader, kernel, WaterPixelsId, pass.Pixels);
                cmd.SetComputeBufferParam(shader, kernel, GroupsId, pass.Groups);
                cmd.DispatchCompute(shader, kernel, 1, 1, 1);
            }

            // The opaque depth with the water surfaces drawn over it (pass LoogaWaterDepth of Looga/Water). The fall
            // sheets do not draw (_LoogaWaterReflectionDepthPass): they have no screen-space reflection.
            private TextureHandle RecordWaterDepth(RenderGraph graph, UniversalCameraData camera,
                UniversalRenderingData rendering, TextureHandle sceneDepth, int width, int height)
            {
                var description = new TextureDesc(width, height)
                {
                    // Without stencil: a stencil doubles the memory (63 MB at 4K), and no water pass uses it.
                    format = GraphicsFormat.D32_SFloat,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    clearBuffer = false,
                    name = "Looga Water Reflection Depth"
                };
                TextureHandle waterDepth = graph.CreateTexture(description);
                var listDescription = new RendererListDesc(_depthTag, rendering.cullResults, camera.camera)
                {
                    renderQueueRange = RenderQueueRange.all,
                    sortingCriteria = SortingCriteria.CommonOpaque
                };
                RendererListHandle list = graph.CreateRendererList(listDescription);

                using var builder = graph.AddRasterRenderPass("Looga Water.Reflection Depth", out DepthData data,
                    profilingSampler);
                data.Material = DepthMaterial;
                data.OpaqueDepth = sceneDepth;
                data.List = list;
                builder.UseTexture(sceneDepth, AccessFlags.Read);
                builder.UseRendererList(list);
                builder.SetRenderAttachmentDepth(waterDepth, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (DepthData pass, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalTexture(OpaqueDepthId, pass.OpaqueDepth);
                    context.cmd.SetGlobalFloat(ReflectionDepthPassId, 1f);
                    context.cmd.DrawProcedural(Matrix4x4.identity, pass.Material, 0, MeshTopology.Triangles, 3);
                    context.cmd.DrawRendererList(pass.List);
                    context.cmd.SetGlobalFloat(ReflectionDepthPassId, 0f);
                });
                return waterDepth;
            }

            // One draw of the water surfaces for the trace and for Surface Depth (both took about 0.2 ms at 4K): the depth
            // target gets the surface depth (as Surface Depth), the color target the calm depth of the bodies (as
            // RecordWaterDepth; red, R32). The fall sheets draw their depth but keep the calm depth behind them.
            private TextureHandle RecordMergedDepth(RenderGraph graph, ContextContainer frame, UniversalCameraData camera,
                UniversalRenderingData rendering, TextureHandle sceneDepth, int width, int height)
            {
                TextureHandle surfaceDepth = graph.CreateTexture(new TextureDesc(width, height)
                {
                    // Without stencil: a stencil doubles the memory (63 MB at 4K), and no water pass uses it.
                    format = GraphicsFormat.D32_SFloat,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    clearBuffer = false,
                    name = "Looga Water Surface Depth"
                });
                TextureHandle calmDepth = graph.CreateTexture(new TextureDesc(width, height)
                {
                    format = GraphicsFormat.R32_SFloat,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    // The far plane = no water. The trace takes only pixels that are nearer than the opaque depth.
                    clearBuffer = true,
                    clearColor = SystemInfo.usesReversedZBuffer ? Color.clear : Color.white,
                    name = "Looga Water Reflection Depth"
                });
                var listDescription = new RendererListDesc(_depthTag, rendering.cullResults, camera.camera)
                {
                    renderQueueRange = RenderQueueRange.all,
                    sortingCriteria = SortingCriteria.CommonOpaque
                };
                RendererListHandle list = graph.CreateRendererList(listDescription);

                using var builder = graph.AddRasterRenderPass("Looga Water.Merged Depth", out DepthData data,
                    profilingSampler);
                data.Material = DepthMaterial;
                data.OpaqueDepth = sceneDepth;
                data.List = list;
                builder.UseTexture(sceneDepth, AccessFlags.Read);
                builder.UseRendererList(list);
                builder.SetRenderAttachment(calmDepth, 0, AccessFlags.Write);
                builder.SetRenderAttachmentDepth(surfaceDepth, AccessFlags.Write);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (DepthData pass, RasterGraphContext context) =>
                {
                    // The surface depth clips as in Surface Depth: against the opaque depth texture.
                    context.cmd.SetGlobalTexture(OpaqueDepthId, pass.OpaqueDepth);
                    context.cmd.SetGlobalFloat(OpaqueDepthOnId, 1f);
                    context.cmd.SetGlobalFloat(MergedDepthPassId, 1f);
                    context.cmd.DrawProcedural(Matrix4x4.identity, pass.Material, 0, MeshTopology.Triangles, 3);
                    context.cmd.DrawRendererList(pass.List);
                    context.cmd.SetGlobalFloat(MergedDepthPassId, 0f);
                    context.cmd.SetGlobalFloat(OpaqueDepthOnId, 0f);
                });
                frame.GetOrCreate<MergedSurfaceDepth>().Depth = surfaceDepth;
                return calmDepth;
            }

            private sealed class DepthData
            {
                internal Material Material;
                internal TextureHandle OpaqueDepth;
                internal RendererListHandle List;
            }

            private sealed class GateData
            {
                internal ComputeShader Shader;
                internal TextureHandle WaterDepth;
                internal TextureHandle SceneDepth;
                internal BufferHandle Pixels;
                internal BufferHandle Groups;
                internal int Width;
                internal int Height;
                internal Vector4 ProjectionTerms;
            }
        }

        private sealed class PyramidPass : ScriptableRenderPass
        {
            internal ComputeShader Shader;
            internal Vector4 Settings;

            public PyramidPass()
            {
                // After the copy of the opaque depth and color, before the water draws.
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
                profilingSampler = new ProfilingSampler("Looga Water.Depth Pyramid");
                ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Color);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                UniversalResourceData resources = frame.Get<UniversalResourceData>();
                UniversalCameraData camera = frame.Get<UniversalCameraData>();
                TextureHandle depth = resources.cameraDepthTexture;
                if (!depth.IsValid()) return;

                int width = camera.cameraTargetDescriptor.width;
                int height = camera.cameraTargetDescriptor.height;
                if (width < 4 || height < 4) return;

                int levels = Mathf.Min(MaximumLevels, 1 + Mathf.FloorToInt(Mathf.Log(Mathf.Min(width, height), 2)));
                var description = new TextureDesc(width >> 1, height >> 1)
                {
                    format = GraphicsFormat.R32_SFloat,
                    enableRandomWrite = true,
                    useMipMap = true,
                    autoGenerateMips = false,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    name = "Looga Water Depth Pyramid"
                };
                TextureHandle pyramid = graph.CreateTexture(description);

                using var builder = graph.AddUnsafePass("Looga Water.Depth Pyramid", out PassData data,
                    profilingSampler);
                data.Shader = Shader;
                data.Kernel = Shader.FindKernel("Reduce");
                data.Depth = depth;
                data.Pyramid = pyramid;
                data.Width = width;
                data.Height = height;
                data.Levels = levels;
                data.Settings = Settings;
                builder.UseTexture(depth, AccessFlags.Read);
                builder.UseTexture(pyramid, AccessFlags.ReadWrite);
                builder.SetGlobalTextureAfterPass(pyramid, PyramidId);
                ReflectionFrameData shared = frame.GetOrCreate<ReflectionFrameData>();
                shared.HiZ = pyramid;
                shared.HiZLevels = levels;
                data.Groups = shared.Groups;
                if (data.Groups.IsValid()) builder.UseBuffer(data.Groups);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) => Build(pass, context));
            }

            // Level 1 reduces the depth texture. Each next level reduces the level before it.
            private static void Build(PassData pass, UnsafeGraphContext context)
            {
                CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                cmd.SetComputeIntParam(pass.Shader, ReversedId, SystemInfo.usesReversedZBuffer ? 1 : 0);
                int sourceWidth = pass.Width;
                int sourceHeight = pass.Height;
                for (int level = 1; level < pass.Levels; level++)
                {
                    int width = Mathf.Max(1, sourceWidth >> 1);
                    int height = Mathf.Max(1, sourceHeight >> 1);
                    if (level == 1)
                    {
                        cmd.SetComputeTextureParam(pass.Shader, pass.Kernel, SourceId, pass.Depth);
                    }
                    else
                    {
                        cmd.SetComputeTextureParam(pass.Shader, pass.Kernel, SourceId, pass.Pyramid);
                    }
                    cmd.SetComputeIntParam(pass.Shader, SourceMipId, Mathf.Max(0, level - 2));
                    SetInts(cmd, pass.Shader, ReductionSizeId, sourceWidth, sourceHeight, width, height);
                    cmd.SetComputeTextureParam(pass.Shader, pass.Kernel, DestinationId, pass.Pyramid, level - 1);
                    Dispatch(cmd, pass.Shader, pass.Kernel, pass.Groups, level - 1, width, height);
                    sourceWidth = width;
                    sourceHeight = height;
                }
                cmd.SetGlobalVector(PyramidSizeId, new Vector4(pass.Width, pass.Height, pass.Levels, 1));
                cmd.SetGlobalVector(ReflectionId, pass.Settings);
            }

            private sealed class PassData
            {
                internal ComputeShader Shader;
                internal int Kernel;
                internal TextureHandle Depth;
                internal TextureHandle Pyramid;
                internal BufferHandle Groups;
                internal int Width;
                internal int Height;
                internal int Levels;
                internal Vector4 Settings;
            }
        }

        // Builds the color pyramid that the water reflection reads (_LoogaWaterReflectionColor). Level 0 has half the
        // camera resolution and holds the previous frame's anti-aliased color moved to the current frame; each next
        // level is a blurred half-size copy. Runs after the depth pyramid, before the water draws.
        private sealed class ColorPass : ScriptableRenderPass
        {
            internal ComputeShader Shader;
            internal bool AntiAliasedColor;

            public ColorPass()
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
                profilingSampler = new ProfilingSampler("Looga Water.Reflection Color");
                ConfigureInput(ScriptableRenderPassInput.Depth | ScriptableRenderPassInput.Color);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                UniversalResourceData resources = frame.Get<UniversalResourceData>();
                UniversalCameraData camera = frame.Get<UniversalCameraData>();
                TextureHandle depth = resources.cameraDepthTexture;
                TextureHandle opaque = resources.cameraOpaqueTexture;
                if (!depth.IsValid() || !opaque.IsValid()) return;

                int width = camera.cameraTargetDescriptor.width;
                int height = camera.cameraTargetDescriptor.height;
                if (width < 4 || height < 4) return;

                // The temporal anti-aliasing output has no jitter, so both frames use the matrices without jitter.
                // The camera renders into intermediate textures (the opaque and depth copies), so the projection
                // is the one for a render texture.
                Matrix4x4 projection = GL.GetGPUProjectionMatrix(camera.camera.projectionMatrix, true);
                Matrix4x4 viewProjection = projection * camera.GetViewMatrix();
                Matrix4x4 previousViewProjection = viewProjection;
                RTHandle history = AntiAliasedColor
                    ? PreviousColor(camera, viewProjection, ref previousViewProjection) : null;

                int colorWidth = Mathf.Max(1, width >> 1);
                int colorHeight = Mathf.Max(1, height >> 1);
                GraphicsFormat format = SystemInfo.IsFormatSupported(GraphicsFormat.B10G11R11_UFloatPack32,
                    GraphicsFormatUsage.LoadStore) ? GraphicsFormat.B10G11R11_UFloatPack32
                    : GraphicsFormat.R16G16B16A16_SFloat;
                var description = new TextureDesc(colorWidth, colorHeight)
                {
                    format = format,
                    enableRandomWrite = true,
                    useMipMap = true,
                    autoGenerateMips = false,
                    filterMode = FilterMode.Trilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    name = "Looga Water Reflection Color"
                };
                TextureHandle pyramid = graph.CreateTexture(description);
                // A level is written to this texture and copied into the pyramid, so no pass reads and writes the
                // same texture.
                var levelDescription = new TextureDesc(Mathf.Max(1, colorWidth >> 1), Mathf.Max(1, colorHeight >> 1))
                {
                    format = format,
                    enableRandomWrite = true,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    name = "Looga Water Reflection Color Level"
                };
                TextureHandle level = graph.CreateTexture(levelDescription);

                using var builder = graph.AddUnsafePass("Looga Water.Reflection Color", out PassData data,
                    profilingSampler);
                data.Shader = Shader;
                data.ReprojectKernel = Shader.FindKernel("Reproject");
                data.DownsampleKernel = Shader.FindKernel("Downsample");
                data.Depth = depth;
                data.Opaque = opaque;
                data.HistoryValid = history != null;
                data.History = history != null ? graph.ImportTexture(history) : opaque;
                data.Pyramid = pyramid;
                data.Level = level;
                data.DepthWidth = width;
                data.DepthHeight = height;
                data.Width = colorWidth;
                data.Height = colorHeight;
                data.Levels = Mathf.Min(ColorLevels,
                    1 + Mathf.FloorToInt(Mathf.Log(Mathf.Min(colorWidth, colorHeight), 2)));
                data.InverseViewProjection = viewProjection.inverse;
                data.PreviousViewProjection = previousViewProjection;
                builder.UseTexture(depth, AccessFlags.Read);
                builder.UseTexture(opaque, AccessFlags.Read);
                if (history != null) builder.UseTexture(data.History, AccessFlags.Read);
                builder.UseTexture(pyramid, AccessFlags.ReadWrite);
                builder.UseTexture(level, AccessFlags.ReadWrite);
                builder.SetGlobalTextureAfterPass(pyramid, ColorId);
                ReflectionFrameData shared = frame.GetOrCreate<ReflectionFrameData>();
                shared.Color = pyramid;
                shared.ColorLevels = data.Levels;
                data.Groups = shared.Groups;
                if (data.Groups.IsValid()) builder.UseBuffer(data.Groups);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) => Build(pass, context));
            }

            // The anti-aliased color of the last frame and the view projection of that frame: the history of the Looga
            // temporal antialiasing, else the history of URP. Null where the camera has no history or the frame of the
            // history is unknown.
            private static RTHandle PreviousColor(UniversalCameraData camera, Matrix4x4 viewProjection,
                ref Matrix4x4 previousViewProjection)
            {
                UniversalCameraHistory historyManager = camera.historyManager;
                if (historyManager == null) return null;

                historyManager.RequestAccess<ReflectionHistory>();
                var matrices = historyManager.GetHistoryForWrite<ReflectionHistory>();
                if (matrices == null) return null;

                matrices.Record(Time.frameCount, viewProjection);
                // The Looga history is the color before the exposure, as the opaque color. A Scene view does not render in
                // each frame, so it reads the opaque color.
                if (camera.cameraType == CameraType.Game &&
                    LoogaPreviousPicture.TryGet(camera.camera, out RTHandle picture, out Matrix4x4 pictureViewProjection, out _,
                        out int frame) && Time.renderedFrameCount - frame <= 1)
                {
                    previousViewProjection = pictureViewProjection;
                    return picture;
                }

                var taa = historyManager.GetHistoryForRead<TaaHistory>();
                RTHandle texture = taa?.GetAccumulationTexture();
                if (texture == null || !texture.rt) return null;

                return matrices.TryGet(taa.GetAccumulationVersion(), out previousViewProjection) ? texture : null;
            }

            private static void Build(PassData pass, UnsafeGraphContext context)
            {
                CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                ComputeShader shader = pass.Shader;
                int kernel = pass.ReprojectKernel;
                cmd.SetComputeMatrixParam(shader, InverseViewProjectionId, pass.InverseViewProjection);
                cmd.SetComputeMatrixParam(shader, PreviousViewProjectionId, pass.PreviousViewProjection);
                cmd.SetComputeIntParam(shader, HistoryValidId, pass.HistoryValid ? 1 : 0);
                SetInts(cmd, shader, ColorSizeId, pass.Width, pass.Height, pass.DepthWidth,
                    pass.DepthHeight);
                cmd.SetComputeTextureParam(shader, kernel, HistoryId, pass.History);
                cmd.SetComputeTextureParam(shader, kernel, OpaqueId, pass.Opaque);
                cmd.SetComputeTextureParam(shader, kernel, DepthId, pass.Depth);
                cmd.SetComputeTextureParam(shader, kernel, DestinationId, pass.Pyramid, 0);
                Dispatch(cmd, shader, kernel, pass.Groups, 0, pass.Width, pass.Height);

                kernel = pass.DownsampleKernel;
                int sourceWidth = pass.Width;
                int sourceHeight = pass.Height;
                for (int level = 1; level < pass.Levels; level++)
                {
                    int width = Mathf.Max(1, sourceWidth >> 1);
                    int height = Mathf.Max(1, sourceHeight >> 1);
                    cmd.SetComputeTextureParam(shader, kernel, SourceId, pass.Pyramid);
                    cmd.SetComputeIntParam(shader, SourceMipId, level - 1);
                    SetInts(cmd, shader, ColorSizeId, width, height, sourceWidth, sourceHeight);
                    cmd.SetComputeTextureParam(shader, kernel, DestinationId, pass.Level, 0);
                    Dispatch(cmd, shader, kernel, pass.Groups, level, width, height);
                    cmd.CopyTexture(pass.Level, 0, 0, 0, 0, width, height, pass.Pyramid, 0, level, 0, 0);
                    sourceWidth = width;
                    sourceHeight = height;
                }
                cmd.SetGlobalVector(ColorParamsId, new Vector4(pass.Levels, 1, pass.HistoryValid ? 1 : 0, 0));
            }

            private sealed class PassData
            {
                internal ComputeShader Shader;
                internal int ReprojectKernel;
                internal int DownsampleKernel;
                internal TextureHandle Depth;
                internal TextureHandle Opaque;
                internal TextureHandle History;
                internal bool HistoryValid;
                internal TextureHandle Pyramid;
                internal TextureHandle Level;
                internal BufferHandle Groups;
                internal int DepthWidth;
                internal int DepthHeight;
                internal int Width;
                internal int Height;
                internal int Levels;
                internal Matrix4x4 InverseViewProjection;
                internal Matrix4x4 PreviousViewProjection;
            }
        }

        // The surface depth that the reflection drew with its calm depth (WaterDepthPass.RecordMergedDepth).
        private sealed class MergedSurfaceDepth : ContextItem
        {
            public TextureHandle Depth;

            public override void Reset()
            {
                Depth = TextureHandle.nullHandle;
            }
        }

        // The textures that the reflection passes of one camera frame share.
        private sealed class ReflectionFrameData : ContextItem
        {
            public TextureHandle WaterDepth;
            // The group counts of all dispatches (WaterDepthPass). Invalid = the dispatches always run.
            public BufferHandle Groups;
            public TextureHandle HiZ;
            public int HiZLevels;
            public TextureHandle Color;
            public int ColorLevels;

            public override void Reset()
            {
                WaterDepth = TextureHandle.nullHandle;
                Groups = BufferHandle.nullHandle;
                HiZ = TextureHandle.nullHandle;
                Color = TextureHandle.nullHandle;
                HiZLevels = 0;
                ColorLevels = 0;
            }
        }

        // Traces one flat-mirror reflection ray for each half-resolution texel of water into the reflection texture
        // (_LoogaWaterSsr) and builds its mip levels.
        private sealed class TracePass : ScriptableRenderPass
        {
            internal ComputeShader Shader;
            internal ComputeShader RaysShader;
            internal Vector4 Settings;
            private static readonly ProfilingSampler RaysSampler = new("Looga Water.Reflection Rays");

            public TracePass()
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
                profilingSampler = new ProfilingSampler("Looga Water.Reflection Trace");
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                if (!frame.Contains<ReflectionFrameData>()) return;
                ReflectionFrameData shared = frame.Get<ReflectionFrameData>();
                if (!shared.WaterDepth.IsValid() || !shared.HiZ.IsValid() || !shared.Color.IsValid()) return;

                UniversalResourceData resources = frame.Get<UniversalResourceData>();
                UniversalCameraData camera = frame.Get<UniversalCameraData>();
                TextureHandle sceneDepth = resources.cameraDepthTexture;
                if (!sceneDepth.IsValid()) return;

                int width = camera.cameraTargetDescriptor.width;
                int height = camera.cameraTargetDescriptor.height;
                int reflectionWidth = Mathf.Max(1, width >> 1);
                int reflectionHeight = Mathf.Max(1, height >> 1);
                var description = new TextureDesc(reflectionWidth, reflectionHeight)
                {
                    format = GraphicsFormat.R16G16B16A16_SFloat,
                    enableRandomWrite = true,
                    useMipMap = true,
                    autoGenerateMips = false,
                    filterMode = FilterMode.Trilinear,
                    wrapMode = TextureWrapMode.Clamp,
                    name = "Looga Water Reflection"
                };
                TextureHandle reflection = graph.CreateTexture(description);
                // A level is written here and copied into the reflection texture, so no pass reads and writes the
                // same texture.
                var levelDescription = new TextureDesc(Mathf.Max(1, reflectionWidth >> 1),
                    Mathf.Max(1, reflectionHeight >> 1))
                {
                    format = GraphicsFormat.R16G16B16A16_SFloat,
                    enableRandomWrite = true,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    name = "Looga Water Reflection Level"
                };
                TextureHandle level = graph.CreateTexture(levelDescription);
                // The trace of this frame and the screen position of each texel in the last frame.
                var currentDescription = new TextureDesc(reflectionWidth, reflectionHeight)
                {
                    format = GraphicsFormat.R16G16B16A16_SFloat,
                    enableRandomWrite = true,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    name = "Looga Water Reflection Current"
                };
                TextureHandle current = graph.CreateTexture(currentDescription);
                var motionDescription = new TextureDesc(reflectionWidth, reflectionHeight)
                {
                    format = GraphicsFormat.R16G16_SFloat,
                    enableRandomWrite = true,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    name = "Looga Water Reflection Motion"
                };
                TextureHandle motion = graph.CreateTexture(motionDescription);

                // The trace uses the jittered matrices, as the depth textures do. The reprojection uses the matrices
                // without jitter.
                Matrix4x4 projection = GL.GetGPUProjectionMatrix(camera.GetProjectionMatrix(), true);
                Matrix4x4 view = camera.GetViewMatrix();
                Matrix4x4 viewProjection = projection * view;
                Matrix4x4 stableViewProjection =
                    GL.GetGPUProjectionMatrix(camera.camera.projectionMatrix, true) * view;
                TraceHistory history = GetHistory(camera);
                RTHandle historyTexture = history?.Require(reflectionWidth, reflectionHeight);
                bool historyValid = history != null && history.Valid;
                Matrix4x4 previousViewProjection = historyValid ? history.ViewProjection : stableViewProjection;
                if (history != null)
                {
                    history.ViewProjection = stableViewProjection;
                    history.Valid = true;
                }

                using var builder = graph.AddUnsafePass("Looga Water.Reflection Trace", out TraceData data,
                    profilingSampler);
                data.Shader = Shader;
                data.TraceKernel = Shader.FindKernel("Trace");
                data.RaysShader = RaysShader;
                data.RaysKernel = HardwareRays && RaysShader && LoogaGiReflections.IsReady(camera.camera) && RaysShader.HasKernel("TraceRays")
                    ? RaysShader.FindKernel("TraceRays") : -1;
                if (data.RaysKernel >= 0 && !RaysShader.IsSupported(data.RaysKernel)) data.RaysKernel = -1;
                data.DownsampleKernel = Shader.FindKernel("Downsample");
                data.ResolveKernel = Shader.FindKernel("Resolve");
                data.Groups = shared.Groups;
                if (data.Groups.IsValid()) builder.UseBuffer(data.Groups);
                data.WaterDepth = shared.WaterDepth;
                data.SceneDepth = sceneDepth;
                data.HiZ = shared.HiZ;
                data.Color = shared.Color;
                data.Reflection = reflection;
                data.Level = level;
                data.Current = current;
                data.Motion = motion;
                data.HasHistory = historyTexture != null;
                data.History = historyTexture != null ? graph.ImportTexture(historyTexture) : current;
                data.HistoryValid = historyValid;
                data.StableViewProjection = stableViewProjection;
                data.PreviousViewProjection = previousViewProjection;
                data.CameraWidth = width;
                data.CameraHeight = height;
                data.Width = reflectionWidth;
                data.Height = reflectionHeight;
                data.Levels = Mathf.Min(ReflectionLevels,
                    1 + Mathf.FloorToInt(Mathf.Log(Mathf.Min(reflectionWidth, reflectionHeight), 2)));
                data.ViewProjection = viewProjection;
                data.InverseViewProjection = viewProjection.inverse;
                data.View = view;
                data.CameraPosition = camera.worldSpaceCameraPos;
                data.ProjectionTerms = new Vector4(projection.m23, projection.m22, camera.camera.nearClipPlane,
                    2f / (height * Mathf.Abs(projection.m11)));
                data.HiZSize = new Vector4(width, height, shared.HiZLevels, 1);
                data.Trace = Settings;
                data.ColorLevels = shared.ColorLevels;
                builder.UseTexture(shared.WaterDepth, AccessFlags.Read);
                builder.UseTexture(sceneDepth, AccessFlags.Read);
                builder.UseTexture(shared.HiZ, AccessFlags.Read);
                builder.UseTexture(shared.Color, AccessFlags.Read);
                builder.UseTexture(reflection, AccessFlags.ReadWrite);
                builder.UseTexture(level, AccessFlags.ReadWrite);
                builder.UseTexture(current, AccessFlags.ReadWrite);
                builder.UseTexture(motion, AccessFlags.ReadWrite);
                if (historyTexture != null) builder.UseTexture(data.History, AccessFlags.ReadWrite);
                builder.SetGlobalTextureAfterPass(reflection, ScreenReflectionId);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (TraceData pass, UnsafeGraphContext context) => Trace(pass, context));
            }

            // The per-camera history of the resolved reflection. Null on the first frame of a camera.
            private static TraceHistory GetHistory(UniversalCameraData camera)
            {
                UniversalCameraHistory historyManager = camera.historyManager;
                if (historyManager == null) return null;

                historyManager.RequestAccess<TraceHistory>();
                return historyManager.GetHistoryForWrite<TraceHistory>();
            }

            private static void Trace(TraceData pass, UnsafeGraphContext context)
            {
                CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                ComputeShader shader = pass.Shader;
                int kernel = pass.TraceKernel;
                bool hasRays = pass.RaysKernel >= 0;
                if (pass.Groups.IsValid())
                {
                    // A skipped frame leaves no reflection in the texture and in its mip levels.
                    CoreUtils.SetRenderTarget(cmd, pass.Reflection, ClearFlag.Color, Color.clear);
                    CoreUtils.SetRenderTarget(cmd, pass.Level, ClearFlag.Color, Color.clear);
                }
                cmd.SetComputeIntParam(shader, RaysFollowId, hasRays ? 1 : 0);
                SetTrace(cmd, shader, kernel, pass);
                Dispatch(cmd, shader, kernel, pass.Groups, 0, pass.Width, pass.Height);
                if (hasRays)
                {
                    using (new ProfilingScope(cmd, RaysSampler))
                    {
                        SetTrace(cmd, pass.RaysShader, pass.RaysKernel, pass);
                        LoogaGiReflections.Bind(context.cmd, pass.RaysShader, pass.RaysKernel, pass.CameraPosition);
                        Dispatch(cmd, pass.RaysShader, pass.RaysKernel, pass.Groups, 0, pass.Width, pass.Height);
                        LoogaGiReflections.Finish(context.cmd, pass.CameraPosition);
                    }
                }

                // Temporal accumulation into level 0, then the history for the next frame.
                kernel = pass.ResolveKernel;
                cmd.SetComputeVectorParam(shader, TemporalId,
                    new Vector4(pass.HistoryValid ? 1 : 0, HistoryWeight, 0, 0));
                cmd.SetComputeTextureParam(shader, kernel, CurrentId, pass.Current);
                cmd.SetComputeTextureParam(shader, kernel, TraceHistoryId, pass.History);
                cmd.SetComputeTextureParam(shader, kernel, MotionInputId, pass.Motion);
                cmd.SetComputeTextureParam(shader, kernel, DestinationId, pass.Reflection, 0);
                Dispatch(cmd, shader, kernel, pass.Groups, 0, pass.Width, pass.Height);
                if (pass.HasHistory)
                {
                    cmd.CopyTexture(pass.Reflection, 0, 0, pass.History, 0, 0);
                }

                kernel = pass.DownsampleKernel;
                int sourceWidth = pass.Width;
                int sourceHeight = pass.Height;
                for (int level = 1; level < pass.Levels; level++)
                {
                    int width = Mathf.Max(1, sourceWidth >> 1);
                    int height = Mathf.Max(1, sourceHeight >> 1);
                    cmd.SetComputeTextureParam(shader, kernel, SourceId, pass.Reflection);
                    cmd.SetComputeIntParam(shader, SourceMipId, level - 1);
                    SetInts(cmd, shader, SizeId, width, height, sourceWidth, sourceHeight);
                    cmd.SetComputeTextureParam(shader, kernel, DestinationId, pass.Level, 0);
                    Dispatch(cmd, shader, kernel, pass.Groups, level, width, height);
                    cmd.CopyTexture(pass.Level, 0, 0, 0, 0, width, height, pass.Reflection, 0, level, 0, 0);
                    sourceWidth = width;
                    sourceHeight = height;
                }
                cmd.SetGlobalVector(ScreenReflectionParamsId, new Vector4(pass.Levels, 1, pass.Width, pass.Height));
            }

            private static void SetTrace(CommandBuffer cmd, ComputeShader shader, int kernel, TraceData pass)
            {
                cmd.SetComputeMatrixParam(shader, ViewProjectionId, pass.ViewProjection);
                cmd.SetComputeMatrixParam(shader, InverseViewProjectionId, pass.InverseViewProjection);
                cmd.SetComputeMatrixParam(shader, ViewId, pass.View);
                cmd.SetComputeVectorParam(shader, CameraPositionId, pass.CameraPosition);
                cmd.SetComputeVectorParam(shader, ProjectionTermsId, pass.ProjectionTerms);
                cmd.SetComputeVectorParam(shader, HiZSizeId, pass.HiZSize);
                cmd.SetComputeVectorParam(shader, TraceId, pass.Trace);
                cmd.SetComputeVectorParam(shader, ColorLevelsId, new Vector4(pass.ColorLevels, 0, 0, 0));
                SetInts(cmd, shader, SizeId, pass.Width, pass.Height, pass.CameraWidth, pass.CameraHeight);
                cmd.SetComputeTextureParam(shader, kernel, WaterDepthId, pass.WaterDepth);
                cmd.SetComputeTextureParam(shader, kernel, SceneDepthId, pass.SceneDepth);
                cmd.SetComputeTextureParam(shader, kernel, HiZId, pass.HiZ);
                cmd.SetComputeTextureParam(shader, kernel, TraceColorId, pass.Color);
                cmd.SetComputeMatrixParam(shader, StableViewProjectionId, pass.StableViewProjection);
                cmd.SetComputeMatrixParam(shader, PreviousViewProjectionId, pass.PreviousViewProjection);
                cmd.SetComputeTextureParam(shader, kernel, DestinationId, pass.Current, 0);
                cmd.SetComputeTextureParam(shader, kernel, MotionId, pass.Motion, 0);
            }

            private sealed class TraceData
            {
                internal ComputeShader Shader;
                internal int TraceKernel;
                internal ComputeShader RaysShader;
                internal int RaysKernel;
                internal int DownsampleKernel;
                internal int ResolveKernel;
                internal BufferHandle Groups;
                internal TextureHandle WaterDepth;
                internal TextureHandle SceneDepth;
                internal TextureHandle HiZ;
                internal TextureHandle Color;
                internal TextureHandle Reflection;
                internal TextureHandle Level;
                internal TextureHandle Current;
                internal TextureHandle Motion;
                internal TextureHandle History;
                internal bool HasHistory;
                internal bool HistoryValid;
                internal Matrix4x4 StableViewProjection;
                internal Matrix4x4 PreviousViewProjection;
                internal int CameraWidth;
                internal int CameraHeight;
                internal int Width;
                internal int Height;
                internal int Levels;
                internal Matrix4x4 ViewProjection;
                internal Matrix4x4 InverseViewProjection;
                internal Matrix4x4 View;
                internal Vector3 CameraPosition;
                internal Vector4 ProjectionTerms;
                internal Vector4 HiZSize;
                internal Vector4 Trace;
                internal int ColorLevels;
            }
        }

        // The resolved reflection of the last frame of a camera (half resolution) and the view projection of that frame,
        // for the temporal accumulation of the reflection trace.
        private sealed class TraceHistory : CameraHistoryItem
        {
            private int _id;
            private int _width;
            private int _height;

            internal Matrix4x4 ViewProjection;
            // True once the texture holds a resolved reflection.
            internal bool Valid;

            public override void OnCreate(BufferedRTHandleSystem owner, uint typeId)
            {
                base.OnCreate(owner, typeId);
                _id = MakeId(0);
            }

            public override void Reset()
            {
                ReleaseHistoryFrameRT(_id);
                _width = 0;
                _height = 0;
                Valid = false;
            }

            // The history texture at this size. A new size starts without history.
            internal RTHandle Require(int width, int height)
            {
                if (width != _width || height != _height)
                {
                    ReleaseHistoryFrameRT(_id);
                    var description = new RenderTextureDescriptor(width, height, GraphicsFormat.R16G16B16A16_SFloat, 0)
                    {
                        enableRandomWrite = true
                    };
                    AllocHistoryFrameRT(_id, 1, ref description, "Looga Water Reflection History");
                    _width = width;
                    _height = height;
                    Valid = false;
                }
                return GetCurrentFrameRT(_id);
            }
        }

        // The view projection matrices of the last two frames of a camera, so the reflection can move the temporal
        // anti-aliasing history (which holds one of these frames) to the current frame.
        private sealed class ReflectionHistory : CameraHistoryItem
        {
            private Matrix4x4 _current;
            private Matrix4x4 _previous;
            private int _currentFrame = -1;
            private int _previousFrame = -1;

            public override void Reset()
            {
                _currentFrame = -1;
                _previousFrame = -1;
            }

            internal void Record(int frame, Matrix4x4 viewProjection)
            {
                if (frame != _currentFrame)
                {
                    _previous = _current;
                    _previousFrame = _currentFrame;
                    _currentFrame = frame;
                }
                _current = viewProjection;
            }

            internal bool TryGet(int frame, out Matrix4x4 viewProjection)
            {
                viewProjection = frame == _currentFrame ? _current : _previous;
                return frame >= 0 && (frame == _currentFrame || frame == _previousFrame);
            }
        }

        // Draws the passes with the LightMode tag LoogaSoftDepth into a depth texture of their own, before the
        // transparent objects. The camera depth stays as it is, so effects in front of these surfaces are not cut;
        // Looga/Water Mist reads the texture and fades out softly in front of them. Only materials after the water
        // queues draw: every Looga/Water material has the pass, and only the soft depth copies of the fall sheets use
        // it.
        private sealed class SoftDepthPass : ScriptableRenderPass
        {
            private const int FirstQueue = 3001;

            // A ShaderTagId may not be made in the static initializer of a renderer feature, so the pass makes it.
            private readonly ShaderTagId _tag;

            public SoftDepthPass()
            {
                _tag = new ShaderTagId("LoogaSoftDepth");
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
                profilingSampler = new ProfilingSampler("Looga Water.Soft Depth");
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                UniversalCameraData camera = frame.Get<UniversalCameraData>();
                UniversalRenderingData rendering = frame.Get<UniversalRenderingData>();
                int width = camera.cameraTargetDescriptor.width;
                int height = camera.cameraTargetDescriptor.height;
                if (width < 1 || height < 1) return;

                var description = new TextureDesc(width, height)
                {
                    // Without stencil: a stencil doubles the memory (63 MB at 4K), and no water pass uses it.
                    format = GraphicsFormat.D32_SFloat,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    clearBuffer = true,
                    name = "Looga Soft Depth"
                };
                TextureHandle depth = graph.CreateTexture(description);
                var listDescription = new RendererListDesc(_tag, rendering.cullResults, camera.camera)
                {
                    renderQueueRange = new RenderQueueRange(FirstQueue, RenderQueueRange.all.upperBound),
                    sortingCriteria = SortingCriteria.CommonOpaque
                };
                RendererListHandle list = graph.CreateRendererList(listDescription);

                using var builder = graph.AddRasterRenderPass("Looga Water.Soft Depth", out PassData data,
                    profilingSampler);
                data.List = list;
                builder.UseRendererList(list);
                builder.SetRenderAttachmentDepth(depth, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(depth, SoftDepthId);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                {
                    context.cmd.DrawRendererList(pass.List);
                    context.cmd.SetGlobalFloat(SoftDepthOnId, 1f);
                });
            }

            private sealed class PassData
            {
                internal RendererListHandle List;
            }
        }

        // Counts the pixels where the camera sees the ocean surface (OceanVisibility).
        private sealed class OceanVisibilityPass : ScriptableRenderPass
        {
            // One of 4 x 4 texels in each frame. The texel moves, so 16 frames test each texel.
            private const int GridStep = 4;
            private static readonly int DepthId = Shader.PropertyToID("_Depth");
            private static readonly int PixelsId = Shader.PropertyToID("_Pixels");
            private static readonly int ClipToWorldId = Shader.PropertyToID("_ClipToWorld");
            private static readonly int GridId = Shader.PropertyToID("_Grid");
            private static readonly int StepId = Shader.PropertyToID("_Step");
            private static readonly int LevelId = Shader.PropertyToID("_Level");

            private ComputeShader _shader;
            private GraphicsBuffer _pixels;
            private int _clearKernel;
            private int _countKernel;

            public OceanVisibilityPass()
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
                profilingSampler = new ProfilingSampler("Looga Water.Ocean Visibility");
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            internal bool Load()
            {
                if (_shader && _pixels != null) return true;
                if (!SystemInfo.supportsComputeShaders || !SystemInfo.supportsAsyncGPUReadback) return false;

                _shader = Resources.Load<ComputeShader>(OceanVisibilityName);
                if (!_shader) return false;

                _clearKernel = _shader.FindKernel("Clear");
                _countKernel = _shader.FindKernel("Count");
                _pixels ??= new GraphicsBuffer(GraphicsBuffer.Target.Structured, 1, sizeof(uint))
                {
                    name = "Looga Ocean Pixels"
                };
                return true;
            }

            internal void Release()
            {
                _pixels?.Release();
                _pixels = null;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                UniversalResourceData resources = frame.Get<UniversalResourceData>();
                UniversalCameraData camera = frame.Get<UniversalCameraData>();
                TextureHandle depth = resources.cameraDepthTexture;
                if (!depth.IsValid()) return;

                using var builder = graph.AddUnsafePass("Looga Water.Ocean Visibility", out PassData data,
                    profilingSampler);
                data.Pass = this;
                data.Depth = depth;
                data.Width = camera.cameraTargetDescriptor.width;
                data.Height = camera.cameraTargetDescriptor.height;
                // The depth comes from a render texture, so the projection is the one for a render texture.
                data.ClipToWorld = (GL.GetGPUProjectionMatrix(camera.GetProjectionMatrix(), true) *
                    camera.GetViewMatrix()).inverse;
                data.Result = OceanVisibility.Get(camera.camera);
                builder.UseTexture(depth, AccessFlags.Read);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) => Count(pass, context));
            }

            private static void Count(PassData data, UnsafeGraphContext context)
            {
                CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                OceanVisibilityPass pass = data.Pass;
                ComputeShader shader = pass._shader;
                // 5 and 16 have no common divisor, so 16 frames visit all texels of a grid cell.
                int cell = Time.renderedFrameCount * 5 % (GridStep * GridStep);
                SetInts(cmd, shader, GridId, data.Width, data.Height, cell % GridStep, cell / GridStep);
                cmd.SetComputeIntParam(shader, StepId, GridStep);
                cmd.SetComputeFloatParam(shader, LevelId, OceanVisibility.Level);
                cmd.SetComputeMatrixParam(shader, ClipToWorldId, data.ClipToWorld);
                cmd.SetComputeBufferParam(shader, pass._clearKernel, PixelsId, pass._pixels);
                cmd.DispatchCompute(shader, pass._clearKernel, 1, 1, 1);
                cmd.SetComputeTextureParam(shader, pass._countKernel, DepthId, data.Depth);
                cmd.SetComputeBufferParam(shader, pass._countKernel, PixelsId, pass._pixels);
                int groupTexels = GridStep * 8;
                cmd.DispatchCompute(shader, pass._countKernel, (data.Width + groupTexels - 1) / groupTexels,
                    (data.Height + groupTexels - 1) / groupTexels, 1);
                data.Result.TestedPixels = data.Width / GridStep * (data.Height / GridStep);
                cmd.RequestAsyncReadback(pass._pixels, data.Result.Callback);
            }

            private sealed class PassData
            {
                internal OceanVisibilityPass Pass;
                internal TextureHandle Depth;
                internal int Width;
                internal int Height;
                internal Matrix4x4 ClipToWorld;
                internal OceanVisibility.CameraResult Result;
            }
        }

        // A depth texture with the opaque depth and the water surfaces (pass LoogaWaterDepth of Looga/Water). It becomes
        // the camera depth texture of the transparent objects; the water itself reads the opaque depth
        // (_LoogaOpaqueDepth). The URP depth texture can be a color copy, so the pass writes a texture of its own.
        private sealed class SurfaceDepthPass : ScriptableRenderPass
        {
            internal Material Material;
            private readonly ShaderTagId _tag;

            public SurfaceDepthPass()
            {
                _tag = new ShaderTagId("LoogaWaterDepth");
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents;
                profilingSampler = new ProfilingSampler("Looga Water.Surface Depth");
                ConfigureInput(ScriptableRenderPassInput.Depth);
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                UniversalResourceData resources = frame.Get<UniversalResourceData>();
                UniversalCameraData camera = frame.Get<UniversalCameraData>();
                UniversalRenderingData rendering = frame.Get<UniversalRenderingData>();
                TextureHandle opaqueDepth = resources.cameraDepthTexture;
                if (!opaqueDepth.IsValid() || !Material) return;

                if (frame.Contains<MergedSurfaceDepth>() && frame.Get<MergedSurfaceDepth>().Depth.IsValid())
                {
                    RecordMergedHandOver(graph, frame.Get<MergedSurfaceDepth>().Depth, opaqueDepth);
                    return;
                }

                TextureDesc source = graph.GetTextureDesc(opaqueDepth);
                var description = new TextureDesc(source.width, source.height)
                {
                    // Without stencil: a stencil doubles the memory (63 MB at 4K), and no water pass uses it.
                    format = GraphicsFormat.D32_SFloat,
                    filterMode = FilterMode.Point,
                    wrapMode = TextureWrapMode.Clamp,
                    clearBuffer = false,
                    name = "Looga Water Surface Depth"
                };
                TextureHandle surfaceDepth = graph.CreateTexture(description);
                var listDescription = new RendererListDesc(_tag, rendering.cullResults, camera.camera)
                {
                    renderQueueRange = RenderQueueRange.all,
                    sortingCriteria = SortingCriteria.CommonOpaque
                };
                RendererListHandle list = graph.CreateRendererList(listDescription);

                using var builder = graph.AddRasterRenderPass("Looga Water.Surface Depth", out PassData data,
                    profilingSampler);
                data.Material = Material;
                data.OpaqueDepth = opaqueDepth;
                data.List = list;
                builder.UseTexture(opaqueDepth, AccessFlags.Read);
                builder.UseRendererList(list);
                builder.SetRenderAttachmentDepth(surfaceDepth, AccessFlags.Write);
                builder.SetGlobalTextureAfterPass(surfaceDepth, CameraDepthId);
                builder.SetGlobalTextureAfterPass(opaqueDepth, OpaqueDepthId);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, RasterGraphContext context) =>
                {
                    context.cmd.SetGlobalTexture(OpaqueDepthId, pass.OpaqueDepth);
                    context.cmd.SetGlobalFloat(OpaqueDepthOnId, 1f);
                    context.cmd.DrawProcedural(Matrix4x4.identity, pass.Material, 0, MeshTopology.Triangles, 3);
                    context.cmd.DrawRendererList(pass.List);
                });
            }

            // The reflection trace already drew the surface depth: only the global textures change, as after the draw.
            private void RecordMergedHandOver(RenderGraph graph, TextureHandle surfaceDepth, TextureHandle opaqueDepth)
            {
                using var builder = graph.AddUnsafePass("Looga Water.Surface Depth", out HandOverData _, profilingSampler);
                builder.UseTexture(surfaceDepth, AccessFlags.Read);
                builder.UseTexture(opaqueDepth, AccessFlags.Read);
                builder.SetGlobalTextureAfterPass(surfaceDepth, CameraDepthId);
                builder.SetGlobalTextureAfterPass(opaqueDepth, OpaqueDepthId);
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (HandOverData _, UnsafeGraphContext context) =>
                    context.cmd.SetGlobalFloat(OpaqueDepthOnId, 1f));
            }

            private sealed class PassData
            {
                internal Material Material;
                internal TextureHandle OpaqueDepth;
                internal RendererListHandle List;
            }

            private sealed class HandOverData
            {
            }
        }

        // Clears the pyramid flag after the transparent objects, so later cameras without a pyramid use the probes.
        // With Surface Depth it gives the camera depth texture back to the passes after the transparent objects.
        private sealed class ResetPass : ScriptableRenderPass
        {
            internal bool RestoreDepth;

            public ResetPass()
            {
                renderPassEvent = RenderPassEvent.AfterRenderingTransparents;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                using var builder = graph.AddUnsafePass("Looga Water.Reflection Reset", out PassData _);
                TextureHandle depth = frame.Get<UniversalResourceData>().cameraDepthTexture;
                if (RestoreDepth && depth.IsValid())
                {
                    builder.UseTexture(depth, AccessFlags.Read);
                    builder.SetGlobalTextureAfterPass(depth, CameraDepthId);
                }
                builder.AllowGlobalStateModification(true);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData _, UnsafeGraphContext context) =>
                {
                    context.cmd.SetGlobalVector(PyramidSizeId, Vector4.zero);
                    context.cmd.SetGlobalVector(ColorParamsId, Vector4.zero);
                    context.cmd.SetGlobalVector(ScreenReflectionParamsId, Vector4.zero);
                    context.cmd.SetGlobalFloat(SoftDepthOnId, 0f);
                    context.cmd.SetGlobalFloat(OpaqueDepthOnId, 0f);
                });
            }

            private sealed class PassData
            {
            }
        }

        // Starts the GPU sample before the transparent objects or ends it after them.
        private sealed class TimingPass : ScriptableRenderPass
        {
            private readonly CustomSampler _sampler;
            private readonly bool _begin;

            public TimingPass(CustomSampler sampler, bool begin)
            {
                _sampler = sampler;
                _begin = begin;
                // The begin pass runs after the pyramid pass, so the time holds only the transparent objects.
                renderPassEvent = begin ? RenderPassEvent.BeforeRenderingTransparents + 1
                    : RenderPassEvent.AfterRenderingTransparents;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                using var builder = graph.AddUnsafePass(_begin ? "Looga Water.Timing Begin" : "Looga Water.Timing End",
                    out PassData data);
                data.Sampler = _sampler;
                data.Begin = _begin;
                builder.AllowPassCulling(false);
                builder.SetRenderFunc(static (PassData pass, UnsafeGraphContext context) =>
                {
                    CommandBuffer cmd = CommandBufferHelpers.GetNativeCommandBuffer(context.cmd);
                    if (pass.Begin)
                    {
                        cmd.BeginSample(pass.Sampler);
                    }
                    else
                    {
                        cmd.EndSample(pass.Sampler);
                    }
                });
            }

            private sealed class PassData
            {
                internal CustomSampler Sampler;
                internal bool Begin;
            }
        }
    }
}
