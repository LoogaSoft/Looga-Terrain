using System.Collections.Generic;
using System.IO;
using LoogaSoft.Terrain.Editor;
using LoogaSoft.Terrain.Surface;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Tests
{
    public sealed class TerrainGroundReliefTests
    {
        private const string OutputFolder = "Assets/Tests/LoogaTerrain/ReliefGenerated";
        private readonly List<Object> _objects = new();
        private TemporaryPipeline _pipeline;
        private (float Height, int Layer) _before;

        [SetUp]
        public void SetUp()
        {
            _before = (TerrainGroundRelief.Height, TerrainGroundRelief.Layer);
            _pipeline = new TemporaryPipeline();
            _pipeline.UseDeferred();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [TearDown]
        public void TearDown()
        {
            TerrainGroundRelief.Enabled = false;
            (TerrainGroundRelief.Height, TerrainGroundRelief.Layer) = _before;
            UnityEditor.AssetDatabase.DeleteAsset(OutputFolder);
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            foreach (Object item in _objects)
            {
                Object.DestroyImmediate(item);
            }
            _objects.Clear();
            _pipeline.Dispose();
        }

        // A red plate lies 0.25 m above a flat ground. Bumps of 0.5 m cover it.
        [Test]
        public void BumpsCoverAPlateAboveTheGround()
        {
            Camera camera = CreateView();
            Color flat = Draw(camera, "off");
            Assert.That(flat.r, Is.GreaterThan(flat.g + 0.5f), "The plate must show above the flat ground.");

            TerrainGroundRelief.Height = 0.5f;
            TerrainGroundRelief.Enabled = true;
            Color bumps = Draw(camera, "on");
            Assert.That(bumps.r, Is.LessThan(bumps.g + 0.2f), "The bumps must cover the plate.");

            TerrainGroundRelief.Layer = 1;
            Assert.That(Draw(camera, "other"), Is.EqualTo(flat), "The bumps are only on the chosen layer.");
            TerrainGroundRelief.Enabled = false;
            Assert.That(Draw(camera, "offAgain"), Is.EqualTo(flat));
        }

        private Camera CreateView()
        {
            TerrainData data = Keep(new TerrainData { heightmapResolution = 33, size = new Vector3(32, 10, 32) });
            UnityEngine.Terrain.CreateTerrainGameObject(data);
            var surface = Keep(ScriptableObject.CreateInstance<LoogaTerrainSurface>());
            surface.SetAutoRebuild(false);
            surface.SetLayers(new[] { new LoogaTerrainSurface.Layer(), new LoogaTerrainSurface.Layer() });
            surface.SetTextureArrays(CreateArray(new Color(0.3f, 0.5f, 0.3f, 1f)), CreateArray(new Color(0.5f, 0.5f, 0.5f, 1f)));
            var world = new GameObject("Looga Terrain").AddComponent<LoogaTerrain>();
            world.GeneratedAssetFolder = OutputFolder;
            world.Surface = surface;
            LoogaTerrainSetupUtility.Configure(world);

            GameObject plate = GameObject.CreatePrimitive(PrimitiveType.Cube);
            plate.transform.position = new Vector3(16f, 0.24f, 16f);
            plate.transform.localScale = new Vector3(2f, 0.02f, 2f);
            var red = Keep(new Material(Shader.Find("Universal Render Pipeline/Unlit")));
            red.SetColor("_BaseColor", Color.red);
            plate.GetComponent<MeshRenderer>().sharedMaterial = red;

            var light = new GameObject("Sun").AddComponent<Light>();
            light.type = LightType.Directional;
            light.transform.rotation = Quaternion.Euler(50f, 30f, 0f);

            var camera = new GameObject("Camera").AddComponent<Camera>();
            camera.clearFlags = CameraClearFlags.SolidColor;
            camera.backgroundColor = Color.blue;
            camera.transform.SetPositionAndRotation(new Vector3(16f, 4f, 11f), Quaternion.Euler(35f, 0f, 0f));
            return camera;
        }

        private Texture2DArray CreateArray(Color color)
        {
            var array = Keep(new Texture2DArray(4, 4, 2, TextureFormat.RGBA32, false, true));
            var pixels = new Color[16];
            System.Array.Fill(pixels, color);
            array.SetPixels(pixels, 0);
            array.SetPixels(pixels, 1);
            array.Apply();
            return array;
        }

        // Draws three frames and gives the color in the center of the plate.
        private static Color Draw(Camera camera, string name)
        {
            var target = new RenderTexture(640, 360, 24, RenderTextureFormat.ARGB32);
            var pixels = new Texture2D(640, 360, TextureFormat.RGBA32, false);
            try
            {
                camera.targetTexture = target;
                for (int frame = 0; frame < 3; frame++)
                {
                    camera.Render();
                }
                RenderTexture.active = target;
                pixels.ReadPixels(new Rect(0, 0, 640, 360), 0, 0);
                pixels.Apply();
                string folder = System.Environment.GetEnvironmentVariable("LOOGA_TEST_PICTURES");
                if (!string.IsNullOrEmpty(folder)) File.WriteAllBytes(Path.Combine(folder, name + ".png"), pixels.EncodeToPNG());
                Vector3 point = camera.WorldToScreenPoint(new Vector3(16f, 0.25f, 16f));
                return pixels.GetPixel((int)point.x, (int)point.y);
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
