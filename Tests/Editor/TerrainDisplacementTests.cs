using System.Collections;
using System.Collections.Generic;
using System.IO;
using LoogaSoft.Lighting;
using LoogaSoft.Terrain.Editor;
using LoogaSoft.Terrain.Surface;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.TestTools;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Tests
{
    // The texture is low for x < 16 m and high for x > 16 m, so the ground goes 0.5 m down on the left and 0.5 m up on the right.
    // A plate lies 0.25 m under the left ground and 0.25 m over the right ground.
    public sealed class TerrainDisplacementTests
    {
        private const string OutputFolder = "Assets/Tests/LoogaTerrain/DisplacementGenerated";
        private const int Width = 640;
        private const int Height = 360;
        private static readonly Vector3 LeftPlate = new(12f, -0.25f, 16f);
        private static readonly Vector3 RightPlate = new(20f, 0.25f, 16f);
        // Smoothness, normal y, occlusion, normal x.
        private static readonly Color s_flatNormal = new(0.1f, 0.5f, 1f, 0.5f);
        private readonly List<Object> _objects = new();
        private TemporaryPipeline _pipeline;
        private LoogaTerrainSurface _surface;

        [SetUp]
        public void SetUp()
        {
            _pipeline = new TemporaryPipeline();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            TerrainDisplacement.Highest = GroundBumps.Displacement;
        }

        [TearDown]
        public void TearDown()
        {
            TerrainDisplacement.Highest = GroundBumps.Displacement;
            UnityEditor.AssetDatabase.DeleteAsset(OutputFolder);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            foreach (Object item in _objects)
            {
                Object.DestroyImmediate(item);
            }
            _objects.Clear();
            _pipeline.Dispose();
        }

        [UnityTest]
        public IEnumerator TheGroundMovesUpAndDown([Values] TemporaryPipeline.Path path)
        {
            _pipeline.Use(path);
            CreateGround(1);
            CreatePlate(LeftPlate);
            CreatePlate(RightPlate);
            Camera camera = CreateCamera(new Vector3(16f, 4f, 11f), Quaternion.Euler(35f, 0f, 0f));
            TerrainDisplacement.Highest = GroundBumps.Off;
            Color[] flat = Draw(camera, path + "_flat");
            Assert.That(IsRed(At(camera, flat, LeftPlate)), Is.False, "The flat ground covers the left plate.");
            Assert.That(IsRed(At(camera, flat, RightPlate)), Is.True, "The right plate is above the flat ground.");

            TerrainDisplacement.Highest = GroundBumps.Displacement;
            Color[] bumps = Draw(camera, path + "_bumps");
            Assert.That(IsRed(At(camera, bumps, LeftPlate)), Is.True, "The ground must go down under the left plate.");
            Assert.That(IsRed(At(camera, bumps, RightPlate)), Is.False, "The ground must go up over the right plate.");
            Assert.That(CountBackground(bumps), Is.Zero, "The passes must have the same depth.");
            Assert.That(LoogaShadowGround.Lowering, Is.EqualTo(1f).Within(0.001f));
            // Low ground is not in the shadow of the terrain heights.
            var open = new Vector3(8f, 0f, 16f);
            Assert.That(At(camera, bumps, open + Vector3.down * 0.5f).g, Is.GreaterThan(At(camera, flat, open).g * 0.8f));

            _surface.SetDisplacement(new LoogaTerrainSurface.DisplacementSettings { Enabled = false });
            // The renderers take a new setting at the next editor update.
            yield return null;
            yield return null;
            Color[] off = Draw(camera, path + "_off");
            Assert.That(IsRed(At(camera, off, RightPlate)), Is.True, "A surface without displacement stays flat.");
            Assert.That(LoogaShadowGround.Lowering, Is.Zero);
        }

        [Test]
        public void TilesHaveNoGapBetweenThem()
        {
            _pipeline.Use(TemporaryPipeline.Path.Deferred);
            CreateGround(2);
            Camera camera = CreateCamera(new Vector3(31f, 1.2f, 12f), Quaternion.Euler(40f, 10f, 0f));
            Assert.That(CountBackground(Draw(camera, "tiles")), Is.Zero);
        }

        [Test]
        public void ABuildGetsTheShader()
        {
            Directory.CreateDirectory(OutputFolder);
            UnityEditor.AssetDatabase.Refresh();
            string path = OutputFolder + "/Surface.asset";
            UnityEditor.AssetDatabase.CreateAsset(ScriptableObject.CreateInstance<LoogaTerrainSurface>(), path);
            var surface = UnityEditor.AssetDatabase.LoadAssetAtPath<LoogaTerrainSurface>(path);
            Assert.That(surface.Displacement.IsActive, Is.True, "Displacement is on by default.");
            Assert.That(surface.UpdateBuildVariants(), Is.True);
            Assert.That(UnityEditor.AssetDatabase.GetDependencies(path), Has.Some.EndsWith("LoogaTerrainSurfaceDisplacement.shader"));
        }

        private void CreateGround(int tiles)
        {
            for (int tile = 0; tile < tiles; tile++)
            {
                TerrainData data = Keep(new TerrainData { heightmapResolution = 33, size = new Vector3(32, 10, 32) });
                UnityEngine.Terrain.CreateTerrainGameObject(data).transform.position = new Vector3(32f * tile, 0f, 0f);
            }
            _surface = Keep(ScriptableObject.CreateInstance<LoogaTerrainSurface>());
            _surface.SetAutoRebuild(false);
            _surface.SetLayers(new[]
            {
                new LoogaTerrainSurface.Layer { Stochastic = false, UVScale = Vector2.one / 32f, ParallaxDepth = 2f }
            });
            _surface.SetTextureArrays(CreateArray(new Color(0.3f, 0.5f, 0.3f, 0f), new Color(0.3f, 0.5f, 0.3f, 1f)),
                CreateArray(s_flatNormal, s_flatNormal));
            _surface.SetDisplacement(new LoogaTerrainSurface.DisplacementSettings { Height = 0.5f });
            var world = new GameObject("Looga Terrain").AddComponent<LoogaTerrain>();
            world.GeneratedAssetFolder = OutputFolder;
            world.Surface = _surface;
            LoogaTerrainSetupUtility.Configure(world);

            var light = new GameObject("Sun").AddComponent<Light>();
            light.type = LightType.Directional;
            light.shadows = LightShadows.Soft;
            light.transform.rotation = Quaternion.Euler(50f, 30f, 0f);
        }

        private void CreatePlate(Vector3 position)
        {
            GameObject plate = GameObject.CreatePrimitive(PrimitiveType.Cube);
            plate.transform.position = position;
            plate.transform.localScale = new Vector3(1.5f, 0.02f, 1.5f);
            var red = Keep(new Material(Shader.Find("Universal Render Pipeline/Unlit")));
            red.SetColor("_BaseColor", Color.red);
            plate.GetComponent<MeshRenderer>().sharedMaterial = red;
        }

        private static Camera CreateCamera(Vector3 position, Quaternion rotation)
        {
            var camera = new GameObject("Camera").AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.blue;
            camera.aspect = (float)Width / Height;
            camera.transform.SetPositionAndRotation(position, rotation);
            return camera;
        }

        // The left half and the right half of each layer have their own color. Alpha is the height.
        private Texture2DArray CreateArray(Color left, Color right)
        {
            var array = Keep(new Texture2DArray(4, 4, 1, TextureFormat.RGBA32, true, true));
            var pixels = new Color[16];
            for (int index = 0; index < pixels.Length; index++)
            {
                pixels[index] = index % 4 < 2 ? left : right;
            }
            array.SetPixels(pixels, 0);
            array.Apply(true);
            return array;
        }

        private static bool IsRed(Color color)
        {
            return color.r > color.g + 0.4f;
        }

        private static Color At(Camera camera, Color[] pixels, Vector3 position)
        {
            Vector3 view = camera.WorldToViewportPoint(position);
            return pixels[(int)(view.y * Height) * Width + (int)(view.x * Width)];
        }

        // The background in the lower half of the picture, where the ground is.
        private static int CountBackground(Color[] pixels)
        {
            int count = 0;
            for (int index = 0; index < pixels.Length / 2; index++)
            {
                if (pixels[index].b > pixels[index].g + 0.4f) count++;
            }
            return count;
        }

        private static Color[] Draw(Camera camera, string name)
        {
            var target = new RenderTexture(Width, Height, 24, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(Width, Height, TextureFormat.RGBA32, false);
            try
            {
                camera.targetTexture = target;
                for (int frame = 0; frame < 3; frame++)
                {
                    camera.Render();
                }
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, Width, Height), 0, 0);
                pixels.Apply();
                string folder = System.Environment.GetEnvironmentVariable("LOOGA_TEST_PICTURES");
                if (!string.IsNullOrEmpty(folder)) File.WriteAllBytes(Path.Combine(folder, name + ".png"), pixels.EncodeToPNG());
                return pixels.GetPixels();
            }
            finally
            {
                RenderTexture.active = null;
                camera.targetTexture = null;
                Object.DestroyImmediate(target);
                Object.DestroyImmediate(pixels);
            }
        }

        private T Keep<T>(T item) where T : Object
        {
            _objects.Add(item);
            return item;
        }
    }
}
