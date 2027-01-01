using System;
using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>The fields of the stamp inspectors.</summary>
    internal static class StampFields
    {
        private const float NumberWidth = 50f;
        private const float Gap = 5f;
        private const int SliderSteps = 200;

        private static readonly int SliderHint = "LoogaStampSlider".GetHashCode();

        /// <summary>The usual values of a setting. They limit only the slider: the number field accepts other values.</summary>
        internal readonly struct Limits
        {
            internal readonly float Low;
            internal readonly float High;
            /// <summary>True for a slider with equal steps for each factor. Low must be more than 0.</summary>
            internal readonly bool IsLogarithmic;

            internal Limits(float low, float high, bool isLogarithmic = false)
            {
                Low = low;
                High = high;
                IsLogarithmic = isLogarithmic;
            }
        }

        // The usual values of the settings that have no Range attribute. Distances are in metres.
        private static readonly Dictionary<string, Limits> Settings = new()
        {
            ["_weight"] = new Limits(0f, 1f),
            ["_density"] = new Limits(0.01f, 10f, true),
            ["_detailSize"] = new Limits(0f, 50f),
            ["_slopeReach"] = new Limits(0f, 20f),
            ["_maxChange"] = new Limits(0f, 50f),
            ["_rimWidth"] = new Limits(0f, 20f),
            ["_rimHeight"] = new Limits(0f, 10f),
            ["_rimBlend"] = new Limits(0f, 50f),
            ["_waterClearance"] = new Limits(0f, 2f),
            ["_apronHeight"] = new Limits(0f, 10f),
            ["_minimumFaceHeight"] = new Limits(0f, 50f),
            ["_variationSize"] = new Limits(1f, 100f),
            ["_contactBand"] = new Limits(0f, 5f),
            ["_maxDepth"] = new Limits(0f, 20f),
            ["_shelfWidth"] = new Limits(0.5f, 200f),
            ["_dropDepth"] = new Limits(0f, 50f),
            ["_dropStart"] = new Limits(0f, 500f),
            ["_dropWidth"] = new Limits(1f, 1000f),
            ["_dropAreaFade"] = new Limits(1f, 1000f),
            ["_beachWidth"] = new Limits(0f, 50f),
            ["_beachMaxHeight"] = new Limits(0f, 10f),
            ["_keepDepth"] = new Limits(0f, 100f),
            ["_valleyErosion"] = new Limits(0f, 0.01f),
            ["_valleyCapacity"] = new Limits(0f, 200f),
            ["_rain"] = new Limits(0f, 0.1f),
            ["_capacity"] = new Limits(0f, 5f),
            ["_dissolve"] = new Limits(0f, 1f),
            ["_deposit"] = new Limits(0f, 1f),
            ["_depthLimit"] = new Limits(0.01f, 2f),
            ["_hardnessScale"] = new Limits(1f, 200f),
            ["_thermalRate"] = new Limits(0f, 1f),
            ["_creep"] = new Limits(0f, 1f),
            ["_tallRock"] = new Limits(1f, 100f),
            ["_width"] = new Limits(0f, 50f),
            ["_smoothness"] = new Limits(0f, 50f),
            ["_trench"] = new Limits(0f, 20f),
            ["_overlapBlend"] = new Limits(0f, 20f),
            ["_fillShoulder"] = new Limits(0f, 20f),
            ["_searchDistance"] = new Limits(0f, 50f),
            ["_boundsPadding"] = new Limits(0f, 20f),
            ["_fade"] = new Limits(0f, 50f),
            ["_noiseSize"] = new Limits(1f, 200f)
        };

        // The ends of the slider that the user drags. They must not move with the value.
        private static Limits _dragLimits;

        /// <summary>The slider limits of a setting of a stamp. False when the setting has its own field.</summary>
        internal static bool TryGetLimits(SerializedProperty property, out Limits limits)
        {
            limits = default;
            return property.propertyType == SerializedPropertyType.Float && Settings.TryGetValue(property.name, out limits) &&
                PropertyUtils.GetAttribute<RangeAttribute>(property) == null;
        }

        /// <summary>A slider with a number field. A value outside the limits makes the slider longer.</summary>
        internal static void Slider(SerializedProperty property, GUIContent label, Limits limits)
        {
            Rect row = EditorGUILayout.GetControlRect();
            label = EditorGUI.BeginProperty(row, label, property);
            Rect field = EditorGUI.PrefixLabel(row, label);
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;
            float value = property.floatValue;
            float least = PropertyUtils.GetAttribute<MinAttribute>(property)?.min ?? float.NegativeInfinity;

            var bar = new Rect(field.x, field.y, Mathf.Max(0f, field.width - NumberWidth - Gap), field.height);
            int control = GUIUtility.GetControlID(SliderHint, FocusType.Passive, bar);
            bool wasDragged = GUIUtility.hotControl == control;
            limits = wasDragged ? _dragLimits : Include(limits, value);
            EditorGUI.BeginChangeCheck();
            float position = GUI.Slider(bar, ToSlider(value, limits), 0f, ToSlider(limits.Low, limits), ToSlider(limits.High, limits),
                GUI.skin.horizontalSlider, GUI.skin.horizontalSliderThumb, true, control);
            if (EditorGUI.EndChangeCheck())
            {
                property.floatValue = Mathf.Max(least, Rounded(limits.IsLogarithmic ? Mathf.Exp(position) : position, limits));
                GUI.FocusControl(null);
            }
            if (!wasDragged && GUIUtility.hotControl == control)
            {
                _dragLimits = limits;
            }

            EditorGUI.BeginChangeCheck();
            EditorGUI.showMixedValue = property.hasMultipleDifferentValues;
            float number = EditorGUI.FloatField(new Rect(field.xMax - NumberWidth, field.y, NumberWidth, field.height),
                property.floatValue);
            EditorGUI.showMixedValue = false;
            if (EditorGUI.EndChangeCheck())
            {
                property.floatValue = Mathf.Max(least, number);
            }
            EditorGUI.indentLevel = indent;
            EditorGUI.EndProperty();
        }

        /// <summary>A slider with two ends for a lowest and a highest value.</summary>
        internal static void MinMaxSlider(SerializedProperty property, GUIContent label, Vector2 limits)
        {
            Rect row = EditorGUILayout.GetControlRect();
            label = EditorGUI.BeginProperty(row, label, property);
            Rect field = EditorGUI.PrefixLabel(row, label);
            int indent = EditorGUI.indentLevel;
            EditorGUI.indentLevel = 0;
            Vector2 value = property.vector2Value;
            EditorGUI.showMixedValue = property.hasMultipleDifferentValues;

            EditorGUI.BeginChangeCheck();
            value.x = EditorGUI.FloatField(new Rect(field.x, field.y, NumberWidth, field.height), value.x);
            value.y = EditorGUI.FloatField(new Rect(field.xMax - NumberWidth, field.y, NumberWidth, field.height), value.y);
            if (EditorGUI.EndChangeCheck())
            {
                property.vector2Value = value;
            }

            float low = value.x;
            float high = value.y;
            EditorGUI.BeginChangeCheck();
            EditorGUI.MinMaxSlider(new Rect(field.x + NumberWidth + Gap, field.y,
                Mathf.Max(0f, field.width - 2f * (NumberWidth + Gap)), field.height), ref low, ref high, limits.x, limits.y);
            if (EditorGUI.EndChangeCheck())
            {
                var steps = new Limits(limits.x, limits.y);
                property.vector2Value = new Vector2(Rounded(low, steps), Rounded(high, steps));
                GUI.FocusControl(null);
            }
            EditorGUI.showMixedValue = false;
            EditorGUI.indentLevel = indent;
            EditorGUI.EndProperty();
        }

        /// <summary>A popup without the header of the property.</summary>
        internal static void Enum<T>(Rect rect, SerializedProperty property, GUIContent label, T[] values, Func<T, string> nameOf)
            where T : Enum
        {
            label = EditorGUI.BeginProperty(rect, label, property);
            int selected = Array.FindIndex(values, value => Convert.ToInt32(value) == property.intValue);
            EditorGUI.showMixedValue = property.hasMultipleDifferentValues;
            EditorGUI.BeginChangeCheck();
            selected = EditorGUI.Popup(rect, label, selected, values.Select(value => new GUIContent(nameOf(value))).ToArray());
            if (EditorGUI.EndChangeCheck() && selected >= 0)
            {
                property.intValue = Convert.ToInt32(values[selected]);
            }
            EditorGUI.showMixedValue = false;
            EditorGUI.EndProperty();
        }

        private static Limits Include(in Limits limits, float value)
        {
            float low = limits.IsLogarithmic && value <= 0f ? limits.Low : Mathf.Min(limits.Low, value);
            return new Limits(low, Mathf.Max(limits.High, value), limits.IsLogarithmic);
        }

        private static float ToSlider(float value, in Limits limits)
        {
            return limits.IsLogarithmic ? Mathf.Log(Mathf.Max(limits.Low, value)) : value;
        }

        // A slider gives numbers that are easy to read: a linear slider has round steps, a logarithmic slider two digits.
        private static float Rounded(float value, in Limits limits)
        {
            float size = limits.IsLogarithmic ? Mathf.Abs(value) / 10f : (limits.High - limits.Low) / SliderSteps;
            if (size <= 0f) return value;
            int digits = Mathf.Clamp(-Mathf.FloorToInt(Mathf.Log10(size)), -6, 6);
            double step = Math.Pow(10d, -digits);
            return (float)Math.Round(Math.Round(value / step) * step, Mathf.Max(0, digits));
        }
    }
}
