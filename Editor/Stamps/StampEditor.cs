using System;
using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// The inspector of the stamps. It shows only settings that have an effect: the settings of the selected falloff shape, of
    /// the selected noise type and of the selected filter. Hidden settings keep their values.
    /// </summary>
    internal abstract class StampEditor : LoogaEditor
    {
        private const string FilterKey = "LoogaSoft.Terrain.Stamps.Filter.";
        private const string WeightNoise = "_weightNoise";
        private const string SecondWeightNoise = "_weight2Noise";
        private const string MoreWeightNoise = "_moreWeightNoise";
        private const string SlopeFilter = "_slopeFilter";
        private const string TextureFilter = "_textureFilterEnabled";
        private const string ClampTexture = "_clampFalloffTexture";
        private const string BreakRepeat = "_breakTextureRepeat";
        private const string FalloffApplyName = "_falloffApply";
        private const string SinkDepth = "_sinkDepth";

        private static readonly Vector2 SlopeLimits = new Vector2(0f, 90f);
        private static readonly Vector2 NorthnessLimits = new Vector2(-1f, 1f);
        private static readonly string[] FilterSettings =
            { "_slopeReach", "_slopeReachFade", TextureFilter, "_otherTextureWeight", "_textureFilters" };
        private static readonly string[] FalloffSettings = { ClampTexture, BreakRepeat, FalloffApplyName, SinkDepth };
        private static readonly string[] WaterBands = { "_edgeBand", "_lowGroundDistance", "_lowGroundHeight" };
        private static readonly GUIContent[] WaterBandLabels =
        {
            new GUIContent("Water Edge Distance", "Weight from the distance past the water edge in metres. Negative inside water."),
            new GUIContent("Low Ground Distance", "Low ground: weight from the distance past the water edge in metres."),
            new GUIContent("Low Ground Height",
                "Low ground: weight from the height above the water level of the nearest edge in metres.")
        };

        private static readonly StampNoiseType[] SimpleNoise = { StampNoiseType.Fbm };
        private static readonly StampNoiseType[] ShapeNoise =
            { StampNoiseType.Fbm, StampNoiseType.Worley, StampNoiseType.WormFbm };
        private static readonly StampNoiseType[] AllNoise =
            { StampNoiseType.Fbm, StampNoiseType.Worley, StampNoiseType.WormFbm, StampNoiseType.Texture };
        // The usual values of a noise. Strengths are in metres or degrees, or a part of the weight.
        private static readonly StampFields.Limits Frequency = new(0.1f, 1000f, true);
        private static readonly StampFields.Limits Offset = new(0f, 100f);
        private static readonly StampFields.Limits Balance = new(-1f, 1f);
        private static readonly StampFields.Limits EdgeStrength = new(0f, 50f);
        private static readonly StampFields.Limits HeightStrength = new(0f, 10f);
        private static readonly StampFields.Limits WeightStrength = new(0f, 5f);
        private const float LongestFade = 50f;

        private List<string> _names;
        private List<TerrainFeature> _filters;

        /// <summary>The filters of the stamp, in the order of the list.</summary>
        internal IReadOnlyList<TerrainFeature> Filters => _filters ??= CreateFilters();

        protected Component Stamp => (Component)target;

        public override void OnInspectorGUI()
        {
            serializedObject.UpdateIfRequiredOrScript();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("m_Script"));
            }
            EditorGUILayout.Space(1f);
            DrawHeaderAttributes(target.GetType());
            DrawBeforeProperties();
            DrawProperties();
            DrawAfterProperties();
            serializedObject.ApplyModifiedProperties();
        }

        /// <summary>The heading of the plain settings that come directly after the filters, or null.</summary>
        protected virtual string HeadingAfterFilters => null;

        /// <summary>False for a setting that has no effect with the current values.</summary>
        protected virtual bool IsShown(string name)
        {
            return true;
        }

        /// <summary>Draws one setting that is not a falloff, a noise or a filter.</summary>
        protected virtual void DrawSetting(string name)
        {
            SerializedProperty property = serializedObject.FindProperty(name);
            if (!StampFields.TryGetLimits(property, out StampFields.Limits limits))
            {
                DrawLoogaProperty(name);
                return;
            }
            if (PropertyUtils.GetAttribute<HeaderAttribute>(property) is { } header)
            {
                DrawHeading(header.header);
            }
            StampFields.Slider(property, LabelOf(property), limits);
        }

        /// <summary>True when a setting passes the test. Objects with different values always pass.</summary>
        protected bool Has(string name, Func<SerializedProperty, bool> test)
        {
            return Passes(serializedObject.FindProperty(name), test);
        }

        protected bool IsOn(string name) => Has(name, property => property.boolValue);

        protected bool IsAboveZero(string name) => Has(name, property => property.floatValue > 0f);

        protected float Value(string name) => serializedObject.FindProperty(name).floatValue;

        private static bool Passes(SerializedProperty property, Func<SerializedProperty, bool> test)
        {
            return property.hasMultipleDifferentValues || test(property);
        }

        private void DrawProperties()
        {
            _names ??= FindNames();
            bool hasFilters = false;
            string heading = HeadingAfterFilters;
            foreach (string name in _names)
            {
                SerializedProperty property = serializedObject.FindProperty(name);
                if (IsFilter(property))
                {
                    if (!hasFilters)
                    {
                        DrawFilters();
                    }
                    hasFilters = true;
                    continue;
                }
                if (name is SecondWeightNoise or MoreWeightNoise || FalloffSettings.Contains(name) || !IsShown(name)) continue;

                if (property.type == nameof(StampFalloff))
                {
                    DrawFalloff(property);
                }
                else if (name == WeightNoise)
                {
                    DrawWeightNoise(property);
                }
                else if (property.type == nameof(StampNoiseSettings))
                {
                    DrawNoise(property, HeightStrength, " m", true);
                }
                else
                {
                    if (hasFilters && heading != null)
                    {
                        DrawHeading(heading);
                        heading = null;
                    }
                    DrawSetting(name);
                }
            }
        }

        private List<string> FindNames()
        {
            var names = new List<string>();
            SerializedProperty property = serializedObject.GetIterator();
            for (bool enter = true; property.NextVisible(enter); enter = false)
            {
                if (property.name != "m_Script")
                {
                    names.Add(property.name);
                }
            }
            return names;
        }

        private static void DrawHeading(string text, string tooltip = null)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(new GUIContent(text, tooltip), EditorStyles.boldLabel);
        }

        #region Falloff
        private void DrawFalloff(SerializedProperty falloff)
        {
            DrawHeading(falloff.displayName, falloff.tooltip);
            SerializedProperty shape = falloff.FindPropertyRelative("_shape");
            EditorGUILayout.PropertyField(shape);
            SerializedProperty clamp = serializedObject.FindProperty(ClampTexture);
            SerializedProperty breakRepeat = serializedObject.FindProperty(BreakRepeat);
            if (!shape.hasMultipleDifferentValues)
            {
                DrawShape(falloff, (FalloffShape)shape.intValue, clamp, breakRepeat);
            }
            DrawObject<LoogaPaintedArea>(falloff, "_paintedArea");
            foreach (string name in new[] { FalloffApplyName, SinkDepth })
            {
                if (serializedObject.FindProperty(name) != null && IsShown(name))
                {
                    DrawLoogaProperty(name);
                }
            }
            if (!shape.hasMultipleDifferentValues)
            {
                StampPreview.DrawFalloff(Stamp, falloff, clamp?.boolValue ?? false, breakRepeat?.boolValue ?? false);
            }
        }

        private void DrawShape(SerializedProperty falloff, FalloffShape shape, SerializedProperty clamp,
            SerializedProperty breakRepeat)
        {
            if (shape == FalloffShape.Global) return;

            SerializedProperty range = falloff.FindPropertyRelative("_range");
            switch (shape)
            {
                case FalloffShape.Box:
                    DrawHardness(range);
                    break;
                case FalloffShape.Range:
                    StampFields.Slider(range.FindPropertyRelative("x"), new GUIContent("Inner Diameter",
                        "Full weight inside this circle. 1 = the size of the stamp."), new StampFields.Limits(0f, 1f));
                    StampFields.Slider(range.FindPropertyRelative("y"), new GUIContent("Outer Diameter",
                        "No weight outside this circle. 1 = the size of the stamp."), new StampFields.Limits(0f, 1f));
                    break;
                case FalloffShape.Texture:
                    DrawObject<Texture2D>(falloff, "_texture");
                    DrawChildren(falloff, "_textureChannel", "_textureAmplitudeBalance");
                    DrawSlider(falloff, "_textureRotation", new StampFields.Limits(-Mathf.PI, Mathf.PI));
                    DrawSlider(falloff, "_textureScale", new StampFields.Limits(0.1f, 10f, true));
                    DrawChildren(falloff, "_textureOffset");
                    if (clamp != null)
                    {
                        EditorGUILayout.PropertyField(clamp);
                    }
                    if (breakRepeat != null && Passes(clamp, property => !property.boolValue))
                    {
                        EditorGUILayout.PropertyField(breakRepeat);
                    }
                    DrawHardness(range);
                    break;
                case FalloffShape.SplineArea:
                    DrawObject<LoogaSplineArea>(falloff, "_splineArea");
                    DrawSlider(falloff, "_splineAreaRange", new StampFields.Limits(0f, 100f));
                    DrawSlider(falloff, "_splineAreaBoost", new StampFields.Limits(-50f, 50f));
                    if (Passes(falloff.FindPropertyRelative("_splineAreaEdge"), property => !property.boolValue))
                    {
                        DrawChildren(falloff, "_splineAreaOutside");
                    }
                    DrawChildren(falloff, "_splineAreaEdge");
                    break;
                case FalloffShape.WaterArea:
                    DrawObject<LoogaWaterArea>(falloff, "_waterArea");
                    DrawSlider(falloff, "_waterAreaRange", new StampFields.Limits(0f, 50f));
                    DrawSlider(falloff, "_waterAreaBoost", new StampFields.Limits(0f, 50f));
                    break;
            }
            DrawChildren(falloff, "_easing");

            SerializedProperty noise = falloff.FindPropertyRelative("_noiseType");
            SerializedProperty more = falloff.FindPropertyRelative("_moreNoiseLevels");
            var levels = new List<StampNoiseList.Level>
            {
                new StampNoiseList.Level(noise, SimpleNoise, () => StampPreview.DrawEdgeNoise(Stamp, falloff),
                    () =>
                    {
                        DrawChildren(falloff, "_noiseSpace");
                        DrawNoiseFields(falloff, "_noise", EdgeStrength);
                    })
            };
            foreach (SerializedProperty level in Elements(more))
            {
                levels.Add(new StampNoiseList.Level(level.FindPropertyRelative("_type"), SimpleNoise,
                    () => StampPreview.DrawEdgeNoiseLevel(Stamp, falloff, level),
                    () => DrawNoiseFields(level, "_", EdgeStrength)));
            }
            StampNoiseList.Draw(new GUIContent("Edge Noise", noise.tooltip), more, levels.ToArray());
        }

        private static void DrawHardness(SerializedProperty range)
        {
            EditorGUILayout.Slider(range.FindPropertyRelative("y"), 0f, 1f,
                new GUIContent("Hardness", "1 = a hard edge. Lower values give a softer edge along the border of the stamp."));
        }
        #endregion

        #region Noise
        // Placement stamps have two fixed levels before the array, and each level after the first one has an operation. The
        // levels of a texture stamp add up.
        private void DrawWeightNoise(SerializedProperty first)
        {
            EditorGUILayout.Space();
            SerializedProperty second = serializedObject.FindProperty(SecondWeightNoise);
            SerializedProperty more = second == null ? first.FindPropertyRelative("_moreLevels")
                : serializedObject.FindProperty(MoreWeightNoise);
            var noises = new List<SerializedProperty> { first };
            if (second != null)
            {
                noises.Add(second);
            }
            noises.AddRange(Elements(more));

            StampNoiseType[] types = second == null ? ShapeNoise : AllNoise;
            StampNoiseList.Level[] levels = noises.Select((noise, index) => WeightLevel(noise, types, index)).ToArray();
            bool isOpen = StampNoiseList.Draw(new GUIContent("Weight Noise",
                "Noise in the weight of the stamp. It makes thin and dense places."), more, levels);
            if (isOpen && levels.Count(level => level.IsUsed) > 1)
            {
                StampPreview.DrawWeightNoise(Stamp, noises);
            }
        }

        private StampNoiseList.Level WeightLevel(SerializedProperty noise, StampNoiseType[] types, int index)
        {
            return new StampNoiseList.Level(noise.FindPropertyRelative("_type"), types,
                () => StampPreview.DrawWeightLevel(Stamp, noise, index),
                () =>
                {
                    if (index > 0 && noise.FindPropertyRelative("_operation") is { } operation)
                    {
                        StampFields.Enum(EditorGUILayout.GetControlRect(), operation, new GUIContent("Combine", operation.tooltip),
                            (StampNoiseOperation[])Enum.GetValues(typeof(StampNoiseOperation)),
                            value => ObjectNames.NicifyVariableName(value.ToString()));
                    }
                    if (noise.FindPropertyRelative("_space") != null)
                    {
                        DrawChildren(noise, "_space");
                    }
                    if (noise.FindPropertyRelative("_type").intValue == (int)StampNoiseType.Texture &&
                        noise.FindPropertyRelative("_texture") != null)
                    {
                        DrawObject<Texture2D>(noise, "_texture");
                        DrawChildren(noise, "_textureScaleOffset", "_textureChannel");
                        DrawSlider(noise, "_amplitude", WeightStrength);
                        DrawSlider(noise, "_balance", Balance);
                        return;
                    }
                    DrawNoiseFields(noise, "_", WeightStrength);
                });
        }

        // Noise that adds to a value. Its levels add up.
        /// <param name="showsSum">Shows the sum of the levels below the open list.</param>
        private void DrawNoise(SerializedProperty noise, StampFields.Limits strength, string unit, bool showsSum)
        {
            SerializedProperty more = noise.FindPropertyRelative("_moreLevels");
            StampNoiseList.Level[] levels = Elements(more).Prepend(noise).Select(level => new StampNoiseList.Level(
                level.FindPropertyRelative("_type"), SimpleNoise,
                () => StampPreview.DrawNoiseLevel(Stamp, level, unit),
                () => DrawNoiseFields(level, "_", strength))).ToArray();
            bool isOpen = StampNoiseList.Draw(LabelOf(noise), more, levels);
            if (isOpen && showsSum && levels.Count(level => level.IsUsed) > 1)
            {
                StampPreview.DrawNoise(Stamp, noise, unit);
            }
        }

        private static IEnumerable<SerializedProperty> Elements(SerializedProperty array)
        {
            return Enumerable.Range(0, array.arraySize).Select(array.GetArrayElementAtIndex);
        }

        private static void DrawNoiseFields(SerializedProperty parent, string prefix, StampFields.Limits strength)
        {
            string Name(string name) => prefix.Length > 1 ? prefix + name : prefix + char.ToLowerInvariant(name[0]) + name.Substring(1);

            DrawSlider(parent, Name("Frequency"), Frequency);
            DrawSlider(parent, Name("Amplitude"), strength);
            DrawSlider(parent, Name("Offset"), Offset);
            DrawSlider(parent, Name("Balance"), Balance);
        }
        #endregion

        #region Filters
        private static bool IsFilter(SerializedProperty property)
        {
            return property.type is nameof(StampRangeFilter) or nameof(StampWaterFilter) or nameof(TerrainFieldFilter) ||
                FilterSettings.Contains(property.name);
        }

        private void DrawFilters()
        {
            string key = FilterKey + target.GetType().Name;
            if (SessionState.GetString(key, string.Empty).Length == 0 && Filters.FirstOrDefault(filter => filter.IsOn()) is { } on)
            {
                SessionState.SetString(key, on.Title);
            }
            TerrainFeatureList.Draw(Filters, key);
        }

        private List<TerrainFeature> CreateFilters()
        {
            var filters = new List<TerrainFeature>();
            foreach (string name in _names ??= FindNames())
            {
                SerializedProperty property = serializedObject.FindProperty(name);
                TerrainFeature filter = property.type switch
                {
                    nameof(StampRangeFilter) => CreateFilter(property, () => DrawRangeFilter(property)),
                    nameof(TerrainFieldFilter) => CreateFilter(property, () => DrawFieldFilter(property)),
                    nameof(StampWaterFilter) => CreateWaterFilter(property),
                    _ => name == TextureFilter ? CreateTextureFilter(property) : null
                };
                if (filter != null)
                {
                    filters.Add(filter);
                }
            }
            return filters;
        }

        private static TerrainFeature CreateFilter(SerializedProperty filter, Action draw)
        {
            SerializedProperty enabled = filter.FindPropertyRelative("_enabled");
            return new TerrainFeature
            {
                Group = "Filters",
                Title = FilterTitle(filter),
                Tooltip = filter.tooltip,
                IsOn = () => enabled.boolValue,
                Switch = isOn => enabled.boolValue = isOn,
                Draw = draw
            };
        }

        private static string FilterTitle(SerializedProperty filter)
        {
            return filter.displayName.Replace("Field Filter", "Terrain Field").Replace(" Filter", string.Empty);
        }

        private TerrainFeature CreateTextureFilter(SerializedProperty enabled)
        {
            return new TerrainFeature
            {
                Group = "Filters",
                Title = "Ground Texture",
                Tooltip = enabled.tooltip,
                IsOn = () => enabled.boolValue,
                Switch = isOn => enabled.boolValue = isOn,
                Draw = () =>
                {
                    DrawLoogaProperty("_otherTextureWeight");
                    DrawLoogaProperty("_textureFilters");
                }
            };
        }

        // A water filter has a switch for each of its parts. The switch in the list is on when one part is on.
        private TerrainFeature CreateWaterFilter(SerializedProperty filter)
        {
            SerializedProperty[] parts = WaterBands.Select(band => filter.FindPropertyRelative(band)).ToArray();
            SerializedProperty[] enabled = parts.Select(part => part.FindPropertyRelative("_enabled")).ToArray();
            return new TerrainFeature
            {
                Group = "Filters",
                Title = FilterTitle(filter),
                Tooltip = filter.tooltip,
                IsOn = () => enabled.Any(part => part.boolValue),
                Switch = isOn =>
                {
                    for (int index = 0; index < enabled.Length; index++)
                    {
                        enabled[index].boolValue = isOn && index == 0;
                    }
                },
                Draw = () =>
                {
                    SerializedProperty area = filter.FindPropertyRelative("_area");
                    EditorGUILayout.PropertyField(area);
                    if (!area.objectReferenceValue && enabled.Any(part => part.boolValue))
                    {
                        EditorGUILayout.HelpBox("Set a water area. The filter has no effect without it.", MessageType.Warning);
                    }
                    for (int index = 0; index < parts.Length; index++)
                    {
                        EditorGUILayout.PropertyField(enabled[index], WaterBandLabels[index]);
                        if (!Passes(enabled[index], property => property.boolValue)) continue;
                        EditorGUI.indentLevel++;
                        DrawRange(parts[index], null, LongestFade, " m");
                        EditorGUI.indentLevel--;
                    }
                }
            };
        }

        private void DrawRangeFilter(SerializedProperty filter)
        {
            bool isSlope = filter.name == SlopeFilter;
            if (isSlope)
            {
                if (serializedObject.FindProperty("_slopeReach") != null)
                {
                    DrawLoogaProperty("_slopeReach");
                }
                if (serializedObject.FindProperty("_slopeReachFade") != null && IsAboveZero("_slopeReach"))
                {
                    DrawLoogaProperty("_slopeReachFade");
                }
            }
            DrawRange(filter, isSlope ? SlopeLimits : null, LongestFade, isSlope ? "°" : " m");
        }

        private void DrawFieldFilter(SerializedProperty filter)
        {
            SerializedProperty field = filter.FindPropertyRelative("_field");
            EditorGUILayout.PropertyField(field);
            Vector2? limits = (TerrainField)field.intValue switch
            {
                TerrainField.Steepness => SlopeLimits,
                TerrainField.Northness => NorthnessLimits,
                _ => null
            };
            // The units of the other fields are different, so their smoothness has no usual values.
            DrawRange(filter, limits, limits is { } known ? 0.5f * (known.y - known.x) : 0f, string.Empty);
        }

        /// <param name="longestFade">End of the smoothness sliders, or 0 for number fields.</param>
        private void DrawRange(SerializedProperty filter, Vector2? limits, float longestFade, string unit)
        {
            if (limits is { } ends)
            {
                SerializedProperty range = filter.FindPropertyRelative("_range");
                StampFields.MinMaxSlider(range, LabelOf(range), ends);
            }
            else
            {
                DrawChildren(filter, "_range");
            }

            SerializedProperty smoothness = filter.FindPropertyRelative("_smoothness");
            if (longestFade > 0f)
            {
                var fade = new StampFields.Limits(0f, longestFade);
                StampFields.Slider(smoothness.FindPropertyRelative("x"),
                    new GUIContent("Smoothness Below", "The weight fades to 0 over this distance below the range."), fade);
                StampFields.Slider(smoothness.FindPropertyRelative("y"),
                    new GUIContent("Smoothness Above", "The weight fades to 0 over this distance above the range."), fade);
            }
            else
            {
                DrawChildren(filter, "_smoothness");
            }
            DrawChildren(filter, "_weight");
            DrawNoise(filter.FindPropertyRelative("_noise"), EdgeStrength, unit, false);
            StampPreview.DrawRange(Stamp, filter, limits, unit);
        }
        #endregion

        #region Fields
        private static void DrawChildren(SerializedProperty parent, params string[] names)
        {
            foreach (string name in names)
            {
                SerializedProperty child = parent.FindPropertyRelative(name);
                EditorGUILayout.PropertyField(child, new GUIContent(ShortName(parent, child), child.tooltip), true);
            }
        }

        // The heading already names the shape, so "Spline Area Range" is "Range" and "Texture Scale" is "Scale".
        private static string ShortName(SerializedProperty parent, SerializedProperty child)
        {
            foreach (string prefix in new[] { "Spline Area ", "Water Area ", "Noise ", "Texture " })
            {
                if (child.displayName.StartsWith(prefix, StringComparison.Ordinal))
                {
                    return child.displayName.Substring(prefix.Length);
                }
            }
            return child.displayName;
        }

        // An object field without the header of the property.
        private static void DrawObject<T>(SerializedProperty parent, string name) where T : Object
        {
            SerializedProperty child = parent.FindPropertyRelative(name);
            EditorGUILayout.ObjectField(child, typeof(T), new GUIContent(child.displayName, child.tooltip));
        }

        private static void DrawSlider(SerializedProperty parent, string name, StampFields.Limits limits)
        {
            SerializedProperty child = parent.FindPropertyRelative(name);
            var label = new GUIContent(ShortName(parent, child), child.tooltip);
            if (PropertyUtils.GetAttribute<RangeAttribute>(child) != null)
            {
                EditorGUILayout.PropertyField(child, label);
                return;
            }
            StampFields.Slider(child, label, limits);
        }

        private static GUIContent LabelOf(SerializedProperty property)
        {
            return new GUIContent(property.displayName, property.tooltip);
        }
        #endregion
    }
}
