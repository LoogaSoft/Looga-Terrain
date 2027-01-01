using LoogaSoft.Terrain.Water;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;

namespace LoogaSoft.Terrain.Tests
{
    // The cameras need no component: the plants and the water find them.
    public sealed class TerrainCamerasTests
    {
        private TerrainData _terrainData;
        private TemporaryPipeline _pipeline;

        // Reads the depth and the color behind the water, without a request of its own.
        private sealed class ProbePass : ScriptableRenderPass
        {
            public bool HasDepth;
            public bool HasColor;

            private sealed class PassData
            {
                public TextureHandle Depth;
            }

            public ProbePass()
            {
                renderPassEvent = RenderPassEvent.BeforeRenderingTransparents + 1;
            }

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frame)
            {
                UniversalResourceData resources = frame.Get<UniversalResourceData>();
                HasColor = resources.cameraOpaqueTexture.IsValid();
                if (!resources.cameraDepthTexture.IsValid()) return;

                // URP can make the texture and leave it empty, so read the depth of the cube.
                using IUnsafeRenderGraphBuilder builder = graph.AddUnsafePass("Probe", out PassData data);
                data.Depth = resources.cameraDepthTexture;
                builder.UseTexture(data.Depth);
                builder.AllowPassCulling(false);
                builder.SetRenderFunc<PassData>((pass, context) =>
                    CommandBufferHelpers.GetNativeCommandBuffer(context.cmd).RequestAsyncReadback((RTHandle)pass.Depth, 0,
                        TextureFormat.RFloat, request => HasDepth = request.GetData<float>()[32 * 64 + 32] > 0f));
            }
        }

        [SetUp]
        public void SetUp()
        {
            _pipeline = new TemporaryPipeline();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            _terrainData = new TerrainData { heightmapResolution = 33, size = new Vector3(32, 10, 32) };
            GameObject terrain = UnityEngine.Terrain.CreateTerrainGameObject(_terrainData);
            terrain.layer = 8;
            terrain.AddComponent<LoogaTerrainTile>();
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Object.DestroyImmediate(_terrainData);
            _pipeline.Dispose();
        }

        [Test]
        public void PlantsLoadAroundEachCameraThatDrawsTheTerrain()
        {
            Camera first = CreateCamera("First");
            CreateCamera("Other Layers").cullingMask = 1;
            CreateCamera("Off").enabled = false;
            CreateCamera("Overlay").GetUniversalAdditionalCameraData().renderType = CameraRenderType.Overlay;
            Transform[] observers = TerrainCameras.FindObservers();
            Assert.That(observers, Is.EqualTo(new[] { first.transform }));
            Assert.That(TerrainCameras.FindObservers(), Is.SameAs(observers), "Equal cameras keep the array.");

            Camera second = CreateCamera("Second");
            Assert.That(TerrainCameras.FindObservers(), Is.EquivalentTo(new[] { first.transform, second.transform }));

            Object.DestroyImmediate(first.gameObject);
            Assert.That(TerrainCameras.FindObservers(), Is.EqualTo(new[] { second.transform }));

            second.enabled = false;
            Assert.That(TerrainCameras.FindObservers(), Is.EqualTo(new[] { second.transform }), "Plants stay between two cameras.");
        }

        [Test]
        public void WaterMakesTheTexturesOfTheCamera()
        {
            Camera camera = CreateCamera("Camera");
            UniversalAdditionalCameraData data = camera.GetUniversalAdditionalCameraData();
            data.requiresDepthOption = CameraOverrideOption.Off;
            data.requiresColorOption = CameraOverrideOption.Off;
            data.renderPostProcessing = false;
            camera.targetTexture = new RenderTexture(64, 64, 24);
            GameObject.CreatePrimitive(PrimitiveType.Cube).transform.position = new Vector3(0f, 0f, 3f);
            try
            {
                Assert.That(Probe(camera), Is.EqualTo((false, false)), "Without water the camera makes no textures.");

                var water = new GameObject("Water").AddComponent<LoogaWaterBody>();
                Assert.That(Probe(camera), Is.EqualTo((true, true)), "Depth and color behind the water.");

                // The memory of the depth texture can still have the old depth here, so only the color shows the end.
                water.enabled = false;
                Assert.That(Probe(camera).Item2, Is.False);
            }
            finally
            {
                RenderTexture target = camera.targetTexture;
                camera.targetTexture = null;
                Object.DestroyImmediate(target);
            }
        }

        private static (bool, bool) Probe(Camera camera)
        {
            var pass = new ProbePass();
            void Enqueue(ScriptableRenderContext context, Camera rendered)
            {
                if (rendered == camera) camera.GetUniversalAdditionalCameraData().scriptableRenderer.EnqueuePass(pass);
            }
            RenderPipelineManager.beginCameraRendering += Enqueue;
            try
            {
                camera.Render();
                AsyncGPUReadback.WaitAllRequests();
            }
            finally
            {
                RenderPipelineManager.beginCameraRendering -= Enqueue;
            }
            return (pass.HasDepth, pass.HasColor);
        }

        private static Camera CreateCamera(string name)
        {
            return new GameObject(name).AddComponent<Camera>();
        }
    }
}
