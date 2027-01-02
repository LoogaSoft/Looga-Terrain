using LoogaSoft.Terrain.Stamps.Editor;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Splines;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    /// <summary>
    /// Tests the color that shows the coverage of a stamp on the ground. Two flat terrains of 100 m are side by side, far from
    /// the world origin. A camera looks down on both.
    /// </summary>
    public sealed class StampFlashTests
    {
        private const int Pixels = 200;
        private const float GroundHeight = 20f;
        private static readonly Vector3 Corner = new Vector3(5000f, 0f, 3000f);

        private sealed class PreviewWindow : EditorWindow
        {
            internal SerializedObject Values;
            internal Component Stamp;
            internal Rect Row;
            internal Vector2 Origin;

            private void OnGUI()
            {
                Values.Update();
                StampPreview.DrawFalloff(Stamp, Values.FindProperty("_falloff"), false, false);
                if (Event.current.type == EventType.Repaint)
                {
                    Row = GUILayoutUtility.GetLastRect();
                }
                else if (Event.current.type == EventType.Layout)
                {
                    Origin = Event.current.mousePosition;
                }
            }
        }

        private readonly TerrainData[] _data = new TerrainData[2];
        private Camera _camera;
        private RenderTexture _target;
        private GameObject _stamp;
        private Color[] _before;

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders || !GraphicsSettings.currentRenderPipeline)
            {
                Assert.Ignore("The color requires the Universal Render Pipeline and compute shaders.");
            }
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            for (int i = 0; i < 2; i++)
            {
                _data[i] = new TerrainData { heightmapResolution = 33, size = new Vector3(100f, 50f, 100f) };
                GameObject terrain = UnityEngine.Terrain.CreateTerrainGameObject(_data[i]);
                terrain.transform.position = Corner + new Vector3(100f * i, GroundHeight, 0f);
            }
            _camera = new GameObject("Camera").AddComponent<Camera>();
            _camera.transform.SetPositionAndRotation(At(100f, 50f, GroundHeight + 100f), Quaternion.Euler(90f, 0f, 0f));
            _camera.fieldOfView = 2f * Mathf.Atan(1f) * Mathf.Rad2Deg;
            _camera.clearFlags = CameraClearFlags.Color;
            _camera.backgroundColor = Color.black;
            _target = new RenderTexture(Pixels, Pixels, 24);
            _camera.targetTexture = _target;
            _stamp = new GameObject("Stamp");
            _stamp.transform.position = At(100f, 50f, GroundHeight);
            _stamp.transform.localScale = new Vector3(60f, 10f, 60f);
            _before = Picture();
        }

        [TearDown]
        public void TearDown()
        {
            StampFlash.End();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            Object.DestroyImmediate(_target);
            foreach (TerrainData data in _data)
            {
                Object.DestroyImmediate(data);
            }
        }

        [Test]
        public void TheFalloffShowsOnBothTerrainsAndOnlyInsideTheStamp()
        {
            var stamp = _stamp.AddComponent<LoogaTextureStamp>();
            stamp.Falloff.SetShape(FalloffShape.Range, new Vector2(0.9f, 1f), FalloffEasing.Linear);

            StampFlash.ShowFalloff(stamp);
            Color[] picture = Picture();

            Assert.That(StampFlash.PieceCount, Is.EqualTo(2));
            Assert.That(Change(picture, 100f, 50f), Is.GreaterThan(0.2f), "Centre, on the border of the terrains");
            Assert.That(Change(picture, 80f, 50f), Is.GreaterThan(0.2f), "First terrain");
            Assert.That(Change(picture, 120f, 50f), Is.GreaterThan(0.2f), "Second terrain");
            Assert.That(Change(picture, 100f, 74f), Is.GreaterThan(0.2f), "Top");
            Assert.That(Change(picture, 65f, 50f), Is.LessThan(0.01f), "Left of the stamp");
            Assert.That(Change(picture, 100f, 15f), Is.LessThan(0.01f), "Below the stamp");
        }

        [Test]
        public void ATurnedBoxShowsInItsPlaceAndNotUpsideDown()
        {
            _stamp.transform.position = At(60f, 75f, GroundHeight);
            _stamp.transform.localScale = new Vector3(60f, 10f, 10f);
            _stamp.transform.rotation = Quaternion.Euler(0f, -30f, 0f);
            var stamp = _stamp.AddComponent<LoogaHeightStamp>();
            stamp.Falloff.SetShape(FalloffShape.Box, Vector2.one, FalloffEasing.Linear);

            StampFlash.ShowFalloff(stamp);
            Color[] picture = Picture();

            Assert.That(Change(picture, 60f, 75f), Is.GreaterThan(0.2f), "Centre");
            Assert.That(Change(picture, 77f, 85f), Is.GreaterThan(0.2f), "Right end, turned up");
            Assert.That(Change(picture, 77f, 65f), Is.LessThan(0.01f), "Mirrored end");
            Assert.That(Change(picture, 60f, 25f), Is.LessThan(0.01f), "Mirrored position");
        }

        [Test]
        public void ASplineAreaShowsTheAreaAndNotTheBoxOfTheStamp()
        {
            var container = new GameObject("Outline").AddComponent<SplineContainer>();
            container.transform.position = At(0f, 0f, GroundHeight);
            container.Spline = new Spline(new[]
            {
                new float3(70f, 0f, 60f), new float3(70f, 0f, 90f), new float3(140f, 0f, 90f), new float3(140f, 0f, 60f)
            }, TangentMode.Linear, true);
            var area = container.gameObject.AddComponent<LoogaSplineArea>();
            area.Set(container, 256, 12f, false);
            var stamp = _stamp.AddComponent<LoogaTextureStamp>();
            stamp.Falloff.SetShape(FalloffShape.SplineArea, Vector2.one, FalloffEasing.Linear);
            stamp.Falloff.SetSplineArea(area, 1f, 0f);

            StampFlash.ShowFalloff(stamp);
            Color[] picture = Picture();

            Assert.That(Change(picture, 80f, 75f), Is.GreaterThan(0.2f), "First terrain");
            Assert.That(Change(picture, 130f, 75f), Is.GreaterThan(0.2f), "Second terrain");
            Assert.That(Change(picture, 100f, 50f), Is.LessThan(0.01f), "Centre of the stamp");
        }

        [Test]
        public void APathShowsItsWidthAndNotTheBoxOfTheStamp()
        {
            _stamp.transform.position = At(0f, 0f, GroundHeight);
            var container = _stamp.AddComponent<SplineContainer>();
            _stamp.transform.localScale = Vector3.one;
            container.Spline = new Spline(new[] { new float3(20f, 0f, 30f), new float3(180f, 0f, 30f) }, TangentMode.Linear);
            var path = _stamp.AddComponent<LoogaSplinePath>();
            path.SetSpline(container, null, FalloffEasing.Linear);
            path.SetHeight(HeightCombineMode.Override, 5f, 5f, 0f, null, FalloffEasing.Linear);

            StampFlash.ShowNoise(path, new[] { new Vector4(1f, 0f, 1f, -1f), default, default, default }, 1, false, 1f);
            Color[] picture = Picture();

            Assert.That(StampFlash.PieceCount, Is.EqualTo(2));
            Assert.That(Change(picture, 50f, 30f), Is.LessThan(0.01f), "No noise, no color");

            StampFlash.ShowFalloff(path);
            picture = Picture();

            Assert.That(Change(picture, 50f, 30f), Is.GreaterThan(0.2f), "First terrain");
            Assert.That(Change(picture, 150f, 33f), Is.GreaterThan(0.2f), "Second terrain");
            Assert.That(Change(picture, 50f, 45f), Is.LessThan(0.01f), "Beside the path");
        }

        [TestCase(typeof(LoogaHeightStamp))]
        [TestCase(typeof(LoogaTextureStamp))]
        [TestCase(typeof(LoogaObjectStamp))]
        [TestCase(typeof(LoogaDetailStamp))]
        [TestCase(typeof(LoogaClearStamp))]
        [TestCase(typeof(LoogaSmoothStamp))]
        [TestCase(typeof(LoogaSnapshotLimit))]
        [TestCase(typeof(LoogaBiome))]
        public void TheWeightNoiseShowsInsideEachTypeOfStamp(System.Type type)
        {
            Component stamp = _stamp.AddComponent(type);

            StampFlash.ShowWeightNoise(stamp, _ => { });
            Color[] picture = Picture();

            Assert.That(Change(picture, 99f, 50f), Is.GreaterThan(0.2f), "Centre");
        }

        [Test]
        public void ANoiseShowsTwoColors()
        {
            var stamp = _stamp.AddComponent<LoogaTextureStamp>();
            stamp.Falloff.SetShape(FalloffShape.Global, Vector2.one, FalloffEasing.Linear);

            StampFlash.ShowNoise(stamp, new[] { new Vector4(60f, 2f, 0f, 0f), default, default, default }, 1, false, 1f);
            Color[] picture = Picture();

            int warm = 0;
            int cold = 0;
            for (int i = 0; i < picture.Length; i++)
            {
                Color change = picture[i] - _before[i];
                warm += change.r - change.b > 0.1f ? 1 : 0;
                cold += change.b - change.r > 0.1f ? 1 : 0;
            }
            Assert.That(warm, Is.GreaterThan(1000));
            Assert.That(cold, Is.GreaterThan(1000));
        }

        [Test]
        public void TheEndRestoresThePictureAndReleasesEverything()
        {
            var stamp = _stamp.AddComponent<LoogaTextureStamp>();
            StampFlash.ShowFalloff(stamp);
            Assert.That(StampFlash.IsShowing, Is.True);
            StampFlash.ShowFalloff(stamp);
            int materials = Resources.FindObjectsOfTypeAll<Material>().Length;

            StampFlash.End();

            Assert.That(StampFlash.IsShowing, Is.False);
            Assert.That(StampFlash.PieceCount, Is.Zero);
            Assert.That(Resources.FindObjectsOfTypeAll<Material>().Length, Is.LessThan(materials));
            Assert.That(Change(Picture(), 100f, 50f), Is.LessThan(0.01f));
        }

        [Test]
        public void TheColorHoldsAndThenFades()
        {
            Assert.That(StampFlash.Opacity(0f), Is.EqualTo(1f));
            Assert.That(StampFlash.Opacity(StampFlash.HoldTime), Is.EqualTo(1f));
            Assert.That(StampFlash.Opacity(StampFlash.HoldTime + 0.5f * StampFlash.FadeTime), Is.EqualTo(0.5f).Within(0.01f));
            Assert.That(StampFlash.Opacity(StampFlash.HoldTime + StampFlash.FadeTime), Is.Zero);
        }

        [Test]
        public void AClickOnAPreviewShowsTheColorAndDoesNotChangeTheStamp()
        {
            var stamp = _stamp.AddComponent<LoogaTextureStamp>();
            stamp.Falloff.SetShape(FalloffShape.Range, new Vector2(0.5f, 1f), FalloffEasing.Linear);
            EditorUtility.ClearDirty(stamp);
            var window = EditorWindow.CreateInstance<PreviewWindow>();
            try
            {
                window.Values = new SerializedObject(stamp);
                window.Stamp = stamp;
                window.Show();
                window.position = new Rect(50f, 50f, 460f, 300f);
                window.SendEvent(new Event { type = EventType.Layout });
                window.SendEvent(new Event { type = EventType.Repaint });
                window.SendEvent(new Event { type = EventType.Layout });
                var label = new Vector2(window.Row.x + 5f, window.Row.center.y) - window.Origin;
                window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = label });
                Assert.That(StampFlash.IsShowing, Is.False, "Click on the label");

                Vector2 image = label + new Vector2(EditorGUIUtility.labelWidth + 40f, 0f);
                window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = image });
                Assert.That(StampFlash.IsShowing, Is.True, "Click on the image");
                Assert.That(EditorUtility.IsDirty(stamp), Is.False);
            }
            finally
            {
                window.Close();
            }
        }

        private static Vector3 At(float x, float z, float height)
        {
            return Corner + new Vector3(x, height, z);
        }

        // The picture is 200 m wide, and its lower left pixel is 50 m below the terrains.
        private float Change(Color[] picture, float x, float z)
        {
            int index = Mathf.FloorToInt(z + 50f) * Pixels + Mathf.FloorToInt(x);
            Color change = picture[index] - _before[index];
            return Mathf.Max(Mathf.Abs(change.r), Mathf.Max(Mathf.Abs(change.g), Mathf.Abs(change.b)));
        }

        private Color[] Picture()
        {
            _camera.Render();
            RenderTexture active = RenderTexture.active;
            RenderTexture.active = _target;
            var copy = new Texture2D(Pixels, Pixels, TextureFormat.RGBA32, false);
            copy.ReadPixels(new Rect(0f, 0f, Pixels, Pixels), 0, 0);
            RenderTexture.active = active;
            Color[] colors = copy.GetPixels();
            Object.DestroyImmediate(copy);
            return colors;
        }
    }
}
