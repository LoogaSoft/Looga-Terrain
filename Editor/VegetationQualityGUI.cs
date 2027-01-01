using LoogaSoft.Instancing;
using LoogaSoft.Terrain.Instances;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>Draws the quality settings of a kind of plant or of one plant. It shows only settings that have an effect.</summary>
    internal static class VegetationQualityGUI
    {
        private const float OverrideWidth = 18f;
        private const int LastLod = 7;
        private const int LastCascade = 16;

        /// <summary>Draws the settings. Returns true when one of them changed.</summary>
        /// <param name="overrides">True shows a checkbox on each setting, which adds it to the fields.</param>
        /// <param name="viewDistance">The draw distance that applies while the setting is 0. 0 when it is not known.</param>
        /// <param name="shadowDistance">The shadow distance that applies while the setting is 0. 0 when it is not known.</param>
        internal static bool Draw(ref InstanceQualitySettings quality, ref VegetationQualityFields fields, VegetationKind kind,
            bool overrides, float viewDistance = 0f, float shadowDistance = 0f)
        {
            string inheritedView = kind == VegetationKind.Object
                ? " 0 uses the distance of the component that places the object."
                : " 0 uses the distance in the settings of the Unity terrain.";
            EditorGUI.BeginChangeCheck();
            quality.ViewDistance = Number("Draw Distance", "Nothing draws beyond this distance, in meters." +
                (viewDistance > 0f ? string.Empty : inheritedView),
                VegetationQualityFields.ViewDistance, ref fields, overrides, quality.ViewDistance, viewDistance);
            quality.ViewFadeDistance = Number("Draw Fade", "Width of the fade before the draw distance, in meters. A shader " +
                "without a fade removes single plants instead.",
                VegetationQualityFields.ViewFadeDistance, ref fields, overrides, quality.ViewFadeDistance);
            BeginRow(VegetationQualityFields.Decorative, ref fields, overrides);
            quality.Decorative = EditorGUILayout.Toggle(new GUIContent("Decorative", "Allows fewer plants, for example far " +
                "away. Plants with colliders cannot use it."), quality.Decorative);
            EndRow();
            if (quality.Decorative)
            {
                DrawDensity(ref quality, ref fields, overrides);
            }

            BeginRow(VegetationQualityFields.ShadowMode, ref fields, overrides);
            quality.ShadowMode = (InstanceShadowMode)EditorGUILayout.EnumPopup("Cast Shadows", quality.ShadowMode);
            EndRow();
            bool castsShadows = quality.ShadowMode != InstanceShadowMode.Off;
            if (castsShadows)
            {
                quality.ShadowDistance = Number("Shadow Distance", "No shadow beyond this distance, in meters. The shadow " +
                    "distance of URP can be shorter." + (shadowDistance > 0f ? string.Empty : " 0 uses the distance of Looga Terrain."),
                    VegetationQualityFields.ShadowDistance, ref fields, overrides, quality.ShadowDistance, shadowDistance);
            }
            DrawMeshSettings(ref quality, ref fields, overrides, castsShadows);
            return EditorGUI.EndChangeCheck();
        }

        private static void DrawDensity(ref InstanceQualitySettings quality, ref VegetationQualityFields fields, bool overrides)
        {
            BeginRow(VegetationQualityFields.Density, ref fields, overrides);
            quality.Density = EditorGUILayout.Slider(new GUIContent("Density", "Share of the plants that draw."), quality.Density, 0f, 1f);
            EndRow();
            quality.DensityFalloffDistance = Number("Density Falloff Start", "Distance where the plants start to get fewer, in " +
                "meters. 0 keeps the density at each distance.",
                VegetationQualityFields.DensityFalloffDistance, ref fields, overrides, quality.DensityFalloffDistance);
            if (quality.DensityFalloffDistance <= 0f) return;

            BeginRow(VegetationQualityFields.FarDensity, ref fields, overrides);
            quality.FarDensity = EditorGUILayout.Slider(new GUIContent("Density At Draw Distance", "Share of the density that is " +
                "left at the draw distance."), quality.FarDensity, 0f, 1f);
            EndRow();
        }

        // Virtual geometry selects its own detail and keeps its own shadows, so it does not read these settings.
        private static void DrawMeshSettings(ref InstanceQualitySettings quality, ref VegetationQualityFields fields, bool overrides,
            bool castsShadows)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(new GUIContent("Without Virtual Geometry", "These settings have no effect on plants and " +
                "objects that draw through virtual geometry."), EditorStyles.boldLabel);
            quality.LodBias = Number("LOD Bias", "Larger values keep the finer meshes farther away. 0 uses the LOD bias of the " +
                "project.", VegetationQualityFields.LodBias, ref fields, overrides, quality.LodBias);
            if (quality.Decorative)
            {
                quality.MinimumPixels = Number("Minimum Size", "Smaller plants do not draw, in pixels on the screen. 0 draws all.",
                    VegetationQualityFields.MinimumPixels, ref fields, overrides, quality.MinimumPixels);
            }
            if (!castsShadows) return;

            quality.ShadowFadeDistance = Number("Shadow Fade", "Width of the band before the shadow distance where the shadows " +
                "get fewer, in meters.", VegetationQualityFields.ShadowFadeDistance, ref fields, overrides, quality.ShadowFadeDistance);
            BeginRow(VegetationQualityFields.MinimumShadowLod, ref fields, overrides);
            quality.MinimumShadowLod = EditorGUILayout.IntSlider(new GUIContent("Minimum Shadow LOD", "The finest LOD that casts " +
                "shadows. Higher values cost less."), quality.MinimumShadowLod, 0, LastLod);
            EndRow();
            // Shadow Distance replaces this setting. It shows only where an older value still applies.
            if (quality.ShadowSplits > 0 || (fields & VegetationQualityFields.ShadowSplits) != 0)
            {
                BeginRow(VegetationQualityFields.ShadowSplits, ref fields, overrides);
                quality.ShadowSplits = EditorGUILayout.IntSlider(new GUIContent("Shadow Cascades", "Number of shadow cascades with " +
                    "these plants. 0 uses all cascades and hides this setting. Use Shadow Distance instead."),
                    quality.ShadowSplits, 0, LastCascade);
                EndRow();
            }
            BeginRow(VegetationQualityFields.ShadowMotion, ref fields, overrides);
            quality.ShadowMotion = (InstanceShadowMotion)EditorGUILayout.EnumPopup(new GUIContent("Shadow Motion",
                "How the wind moves the shadows. Automatic: up to the wind distance of the shadow renderer. Animated: always. " +
                "Freeze Beyond: up to the freeze distance. Static: never."), quality.ShadowMotion);
            EndRow();
            if (quality.ShadowMotion != InstanceShadowMotion.FreezeBeyond) return;

            quality.ShadowFreezeDistance = Number("Shadow Freeze Distance", "Shadows farther away than this do not move with " +
                "the wind, in meters.", VegetationQualityFields.ShadowMotion, ref fields, overrides, quality.ShadowFreezeDistance);
        }

        // A value of 0 shows the distance that applies in its place.
        private static float Number(string label, string tooltip, VegetationQualityFields field,
            ref VegetationQualityFields fields, bool overrides, float value, float inherited = 0f)
        {
            BeginRow(field, ref fields, overrides);
            EditorGUI.BeginChangeCheck();
            float next = EditorGUILayout.DelayedFloatField(new GUIContent(label, tooltip), value > 0f ? value : inherited);
            if (EditorGUI.EndChangeCheck())
            {
                value = Mathf.Max(inherited > 0f ? 1f : 0f, next);
            }
            EndRow();
            return value;
        }

        private static void BeginRow(VegetationQualityFields field, ref VegetationQualityFields fields, bool overrides)
        {
            EditorGUILayout.BeginHorizontal();
            bool enabled = !overrides || (fields & field) != 0;
            if (overrides)
            {
                enabled = EditorGUILayout.Toggle(new GUIContent(string.Empty, "On: this plant has its own value. Off: it uses the " +
                    "value of all plants of its kind."), enabled, GUILayout.Width(OverrideWidth));
                fields = enabled ? fields | field : fields & ~field;
            }
            EditorGUI.BeginDisabledGroup(!enabled);
        }

        private static void EndRow()
        {
            EditorGUI.EndDisabledGroup();
            EditorGUILayout.EndHorizontal();
        }
    }
}
