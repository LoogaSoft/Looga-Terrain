using System;
using System.Collections.Generic;
using LoogaSoft.Terrain.Stamps.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    /// <summary>Tests the inspector of the stamps.</summary>
    public sealed class StampEditorTests
    {
        private const string StateKey = "LoogaSoft.Terrain.Stamps.Filter.";

        private static readonly Type[] StampTypes =
        {
            typeof(LoogaHeightStamp), typeof(LoogaTextureStamp), typeof(LoogaObjectStamp), typeof(LoogaDetailStamp),
            typeof(LoogaClearStamp), typeof(LoogaSmoothStamp), typeof(LoogaTalusStamp), typeof(LoogaContactStamp),
            typeof(LoogaErosionStamp), typeof(LoogaGroundRise), typeof(LoogaRockGround), typeof(LoogaWaterBed),
            typeof(LoogaSnapshotLimit), typeof(LoogaPadStamp), typeof(LoogaSplinePath), typeof(LoogaBiome)
        };

        // Draws an inspector, so that errors of the layout fail the test.
        private sealed class TestWindow : EditorWindow
        {
            internal UnityEditor.Editor Inspector;

            private void OnGUI()
            {
                if (Inspector)
                {
                    Inspector.OnInspectorGUI();
                }
            }
        }

        private sealed class SliderWindow : EditorWindow
        {
            internal SerializedProperty Property;
            internal Rect Row;
            // Events of a window count from its tab bar. This is the mouse position of an event at 0, 0.
            internal Vector2 Origin;

            private void OnGUI()
            {
                StampFields.Slider(Property, GUIContent.none, new StampFields.Limits(0f, 100f));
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

        private sealed class NoiseListWindow : EditorWindow
        {
            internal SerializedProperty More;
            internal StampNoiseList.Level[] Levels;
            internal bool IsDisabled;
            internal bool IsOpen;
            internal Rect List;
            internal Vector2 Origin;

            private void OnGUI()
            {
                using (new EditorGUI.DisabledScope(IsDisabled))
                {
                    EditorGUILayout.BeginVertical();
                    IsOpen = StampNoiseList.Draw(new GUIContent("Noise"), More, Levels);
                    EditorGUILayout.EndVertical();
                }
                if (Event.current.type == EventType.Repaint)
                {
                    List = GUILayoutUtility.GetLastRect();
                }
                else if (Event.current.type == EventType.Layout)
                {
                    Origin = Event.current.mousePosition;
                }
            }
        }

        private TestWindow _window;
        private GameObject _stamp;

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            _stamp = new GameObject("Stamp");
            _stamp.transform.localScale = new Vector3(120f, 20f, 80f);
            _window = EditorWindow.CreateInstance<TestWindow>();
            _window.Show();
            _window.position = new Rect(50f, 50f, 460f, 900f);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_window.Inspector);
            _window.Close();
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [TestCaseSource(nameof(StampTypes))]
        public void EachStampDrawsAllShapesNoisesAndFiltersWithoutAChange(Type type)
        {
            Component stamp = _stamp.AddComponent(type);
            _window.Inspector = UnityEditor.Editor.CreateEditor(stamp);
            Assert.That(_window.Inspector, Is.InstanceOf<StampEditor>());
            var editor = (StampEditor)_window.Inspector;

            foreach (FalloffShape shape in Enum.GetValues(typeof(FalloffShape)))
            {
                foreach (StampNoiseType noise in Enum.GetValues(typeof(StampNoiseType)))
                {
                    SetAll(stamp, shape, noise);
                    string before = EditorJsonUtility.ToJson(stamp);
                    Draw();
                    Assert.That(EditorJsonUtility.ToJson(stamp), Is.EqualTo(before), shape + ", " + noise);
                }
            }
            foreach (TerrainFeature filter in editor.Filters)
            {
                SessionState.SetString(StateKey + type.Name, filter.Title);
                Draw();
            }
            SessionState.EraseString(StateKey + type.Name);
        }

        [Test]
        public void AnObjectStampListsItsFiltersWithTheirSwitches()
        {
            var stamp = _stamp.AddComponent<LoogaObjectStamp>();
            _window.Inspector = UnityEditor.Editor.CreateEditor(stamp);
            var editor = (StampEditor)_window.Inspector;
            var titles = new List<string>();
            foreach (TerrainFeature filter in editor.Filters)
            {
                titles.Add(filter.Title);
                Assert.That(filter.IsOn(), Is.False, filter.Title);
                filter.Switch(true);
                Assert.That(filter.IsOn(), Is.True, filter.Title);
            }
            editor.serializedObject.ApplyModifiedProperties();

            Assert.That(titles, Is.EqualTo(new[]
                { "Slope", "Height", "Water", "Terrain Field", "Terrain Field 2", "Ground Texture" }));
            Assert.That(stamp.SlopeFilter.Enabled && stamp.HeightFilter.Enabled && stamp.WaterFilter.EdgeBand.Enabled &&
                stamp.FieldFilter.Enabled && stamp.FieldFilter2.Enabled && stamp.TextureFilterEnabled, Is.True);
        }

        [TestCaseSource(nameof(StampTypes))]
        public void ValuesOutsideTheSlidersStay(Type type)
        {
            Component stamp = _stamp.AddComponent(type);
            SetAll(stamp, FalloffShape.Range, StampNoiseType.Fbm);
            var values = new SerializedObject(stamp);
            SerializedProperty property = values.GetIterator();
            while (property.Next(true))
            {
                if (property.propertyType == SerializedPropertyType.Float &&
                    property.propertyPath.StartsWith("_", StringComparison.Ordinal))
                {
                    property.floatValue = 1234.5f;
                }
            }
            values.ApplyModifiedPropertiesWithoutUndo();
            _window.Inspector = UnityEditor.Editor.CreateEditor(stamp);

            string before = EditorJsonUtility.ToJson(stamp);
            Draw();

            Assert.That(EditorJsonUtility.ToJson(stamp), Is.EqualTo(before));
        }

        [Test]
        public void ADraggedSliderKeepsItsEndsAndTheValueFollowsTheMouse()
        {
            var stamp = _stamp.AddComponent<LoogaObjectStamp>();
            var values = new SerializedObject(stamp);
            SerializedProperty property = values.FindProperty("_weightNoise._frequency");
            property.floatValue = 400f;
            var window = EditorWindow.CreateInstance<SliderWindow>();
            try
            {
                window.Property = property;
                window.Show();
                window.position = new Rect(50f, 50f, 460f, 100f);
                window.SendEvent(new Event { type = EventType.Layout });
                window.SendEvent(new Event { type = EventType.Repaint });
                // A repaint can use the position of the real mouse, so the last event before the drag is a layout.
                window.SendEvent(new Event { type = EventType.Layout });
                // The number field takes the last 55 points of the row.
                float width = window.Row.width - 55f;
                float y = window.Row.center.y - window.Origin.y;
                float right = window.Row.x + width - 5f - window.Origin.x;
                window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = new Vector2(right, y) });
                for (int step = 1; step <= 10; step++)
                {
                    var mouse = new Vector2(right - 0.05f * step * width, y);
                    window.SendEvent(new Event { type = EventType.MouseDrag, mousePosition = mouse });
                }
                window.SendEvent(new Event { type = EventType.MouseUp, mousePosition = new Vector2(right - 0.5f * width, y) });

                Assert.That(property.floatValue, Is.EqualTo(200f).Within(15f));
            }
            finally
            {
                window.Close();
            }
        }

        [Test]
        public void TheNoiseListAddsTheFirstFreeLevelAndKeepsTheValuesOfARemovedLevel()
        {
            var stamp = _stamp.AddComponent<LoogaObjectStamp>();
            var values = new SerializedObject(stamp);
            StampNoiseList.Level[] levels = { Level(values, "_weightNoise"), Level(values, "_weight2Noise") };
            SerializedProperty more = values.FindProperty("_moreWeightNoise");
            Assert.That(levels[0].IsUsed || levels[1].IsUsed, Is.False);

            StampNoiseList.Add(more, levels);
            Assert.That(levels[0].IsUsed, Is.True);
            Assert.That(levels[1].IsUsed, Is.False);

            StampNoiseList.Add(more, levels);
            values.FindProperty("_weightNoise._frequency").floatValue = 42f;
            StampNoiseList.Remove(levels[0]);
            values.ApplyModifiedProperties();
            Assert.That(stamp.WeightNoise.Type, Is.EqualTo(StampNoiseType.None));
            Assert.That(stamp.WeightNoise.Frequency, Is.EqualTo(42f));
            Assert.That(stamp.Weight2Noise.Type, Is.EqualTo(StampNoiseType.Fbm));
            Assert.That(more.isExpanded, Is.True);

            StampNoiseList.Add(more, levels);
            values.ApplyModifiedProperties();
            Assert.That(stamp.WeightNoise.Type, Is.EqualTo(StampNoiseType.Fbm));
            Assert.That(more.arraySize, Is.Zero);
        }

        // Each new level has two times the frequency and half of the strength of the level before it.
        [TestCase(false)]
        [TestCase(true)]
        public void AClickOnTheHeaderOpensAndClosesANoiseList(bool isDisabled)
        {
            var stamp = _stamp.AddComponent<LoogaObjectStamp>();
            var values = new SerializedObject(stamp);
            SerializedProperty more = values.FindProperty("_moreWeightNoise");
            SerializedProperty type = values.FindProperty("_weightNoise._type");
            more.isExpanded = false;
            var window = EditorWindow.CreateInstance<NoiseListWindow>();
            try
            {
                window.More = more;
                window.IsDisabled = isDisabled;
                window.Levels = new[]
                {
                    new StampNoiseList.Level(type, new[] { StampNoiseType.Fbm }, () => { }, () => { })
                };
                window.Show();
                window.position = new Rect(50f, 50f, 460f, 300f);

                DrawList();
                Assert.That(window.IsOpen, Is.False, "a list without levels");
                ClickHeader();
                Assert.That(more.isExpanded, Is.False, "a list without levels");

                type.intValue = (int)StampNoiseType.Fbm;
                DrawList();
                float closedHeight = window.List.height;
                Assert.That(window.IsOpen, Is.False);

                ClickHeader();
                DrawList();
                Assert.That(window.IsOpen, Is.True);
                Assert.That(window.List.height, Is.GreaterThan(closedHeight));

                ClickHeader();
                DrawList();
                Assert.That(window.IsOpen, Is.False);
                Assert.That(window.List.height, Is.EqualTo(closedHeight));
                Assert.That(type.intValue, Is.EqualTo((int)StampNoiseType.Fbm));
            }
            finally
            {
                window.Close();
            }

            void DrawList()
            {
                window.SendEvent(new Event { type = EventType.Layout });
                window.SendEvent(new Event { type = EventType.Repaint, mousePosition = new Vector2(-50f, -50f) });
                window.SendEvent(new Event { type = EventType.Layout });
            }

            void ClickHeader()
            {
                var mouse = new Vector2(window.List.x + 60f, window.List.y + 14f) - window.Origin;
                window.SendEvent(new Event { type = EventType.MouseDown, mousePosition = mouse });
                window.SendEvent(new Event { type = EventType.MouseUp, mousePosition = mouse });
            }
        }

        [TestCase(typeof(LoogaObjectStamp), "_weightNoise._", "_weight2Noise._", "_moreWeightNoise")]
        [TestCase(typeof(LoogaSmoothStamp), "_heightNoise._", null, "_heightNoise._moreLevels")]
        [TestCase(typeof(LoogaHeightStamp), "_falloff._noise", null, "_falloff._moreNoiseLevels")]
        public void TheNoiseListGrowsToFourLevels(Type type, string first, string second, string array)
        {
            var values = new SerializedObject(_stamp.AddComponent(type));
            bool isFalloff = first.EndsWith("_noise", StringComparison.Ordinal);
            SerializedProperty firstType = values.FindProperty(first + (isFalloff ? "Type" : "type"));
            values.FindProperty(first + (isFalloff ? "Frequency" : "frequency")).floatValue = 16f;
            values.FindProperty(first + (isFalloff ? "Amplitude" : "amplitude")).floatValue = 8f;
            if (second != null)
            {
                values.FindProperty(second + "frequency").floatValue = 32f;
                values.FindProperty(second + "amplitude").floatValue = 4f;
            }
            SerializedProperty more = values.FindProperty(array);
            List<StampNoiseList.Level> Levels()
            {
                var levels = new List<StampNoiseList.Level> { LevelOf(firstType) };
                if (second != null)
                {
                    levels.Add(LevelOf(values.FindProperty(second + "type")));
                }
                for (int index = 0; index < more.arraySize; index++)
                {
                    levels.Add(LevelOf(more.GetArrayElementAtIndex(index).FindPropertyRelative("_type")));
                }
                return levels;
            }

            for (int click = 0; click < 6; click++)
            {
                StampNoiseList.Add(more, Levels());
            }

            List<StampNoiseList.Level> all = Levels();
            Assert.That(all.Count, Is.EqualTo(4));
            Assert.That(all.TrueForAll(level => level.IsUsed), Is.True);
            SerializedProperty last = more.GetArrayElementAtIndex(more.arraySize - 1);
            Assert.That(last.FindPropertyRelative("_frequency").floatValue, Is.EqualTo(128f));
            Assert.That(last.FindPropertyRelative("_amplitude").floatValue, Is.EqualTo(1f));
        }

        [Test]
        public void ThePreviewShaderCompiles()
        {
            var shader = AssetDatabase.LoadAssetAtPath<Shader>(
                "Packages/com.loogasoft.loogaterrain/Editor/Stamps/StampPreview.shader");
            Assert.That(shader, Is.Not.Null);
            var material = new Material(shader);
            ShaderUtil.CompilePass(material, 0, true);
            Object.DestroyImmediate(material);
            Assert.That(ShaderUtil.ShaderHasError(shader), Is.False);
        }

        private static StampNoiseList.Level Level(SerializedObject values, string name)
        {
            return LevelOf(values.FindProperty(name + "._type"));
        }

        private static StampNoiseList.Level LevelOf(SerializedProperty type)
        {
            return new StampNoiseList.Level(type, new[] { StampNoiseType.Fbm }, null, null);
        }

        private void Draw()
        {
            _window.SendEvent(new Event { type = EventType.Layout });
            _window.SendEvent(new Event { type = EventType.Repaint, mousePosition = new Vector2(-50f, -50f) });
        }

        // Sets all shapes and noises with all levels, opens the lists and turns all switches on.
        private static void SetAll(Component stamp, FalloffShape shape, StampNoiseType noise)
        {
            var values = new SerializedObject(stamp);
            SerializedProperty property = values.GetIterator();
            while (property.Next(true))
            {
                if (property.name == "_shape")
                {
                    property.intValue = (int)shape;
                }
                else if (property.name is "_type" or "_noiseType")
                {
                    property.intValue = (int)noise;
                }
                else if (property.name is "_moreLevels" or "_moreNoiseLevels")
                {
                    property.arraySize = 3;
                    property.isExpanded = true;
                }
                else if (property.name == "_moreWeightNoise")
                {
                    property.arraySize = 2;
                    property.isExpanded = true;
                }
                else if (property.name == "_enabled")
                {
                    property.boolValue = true;
                }
            }
            values.ApplyModifiedPropertiesWithoutUndo();
        }
    }
}
