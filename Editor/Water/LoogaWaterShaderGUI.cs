using System.Collections.Generic;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>
    /// Material inspector of Looga/Water. It shows the few settings that differ between water types in short groups.
    /// The other settings appear only with Show All Settings.
    /// </summary>
    /// <remarks>
    /// Settings that every water material shares are constants in LoogaWaterInput.hlsl, not material properties.
    /// Properties with HideInInspector are set by scripts (water network, ocean waves, weld field) and stay hidden.
    /// </remarks>
    internal sealed class LoogaWaterShaderGUI : ShaderGUI
    {
        private const string StateKey = "LoogaSoft.Terrain.WaterMaterial.";
        private const string ShowAllKey = StateKey + "ShowAll";

        private readonly struct Setting
        {
            public readonly string Name;
            public readonly string Label;
            public readonly string Tooltip;

            public Setting(string name, string label, string tooltip)
            {
                Name = name;
                Label = label;
                Tooltip = tooltip;
            }
        }

        private sealed class Group
        {
            public string Title;
            public bool Open;
            // Shader keyword toggle property that turns the group on and off. Null = always on.
            public string Toggle;
            public string Keyword;
            public Setting[] Settings;
        }

        private static readonly Group[] Groups =
        {
            new()
            {
                Title = "Water Color",
                Open = true,
                Settings = new Setting[]
                {
                    new("_DeepColor", "Deep Color", "Color of deep water: the light that the water scatters back."),
                    new("_Absorption", "Absorption (RGB)",
                        "How fast the water absorbs red, green and blue light per meter. High red gives blue-green water."),
                    new("_AbsorptionScale", "Murkiness", "Multiplies the absorption. Higher values make the water less clear."),
                    new("_SSSColor", "Crest Glow Color", "Color of the sunlight that shines through thin wave crests."),
                    new("_SSSStrength", "Crest Glow", "Strength of the sunlight through the wave crests.")
                }
            },
            new()
            {
                Title = "Surface",
                Open = true,
                Settings = new Setting[]
                {
                    new("_Smoothness", "Smoothness", "Higher values give sharper reflections and a smaller sun highlight."),
                    new("_ScreenReflection", "Scene Reflection",
                        "Strength of the reflection of the scene (screen-space). 0 = only the sky and the probes."),
                    new("_FresnelMax", "Max Reflection",
                        "Largest share of reflection at grazing angles. Lower values keep the water color in the distance."),
                    new("_RefractionStrength", "Refraction", "How much the waves bend the view of the ground under the water.")
                }
            },
            new()
            {
                Title = "Waves",
                Open = true,
                Settings = new Setting[]
                {
                    new("_WaveScale", "Wave Height", "Height of the wind waves. 0 = flat water."),
                    new("_DetailStrengthA", "Large Ripples", "Strength of the large ripple layer."),
                    new("_DetailStrengthB", "Small Ripples", "Strength of the small ripple layer."),
                    new("_SwellStrength", "Swell", "Strength of the very large, slow swell."),
                    new("_FarDetail", "Far Ripples", "Ripple strength far from the camera, as a share of the near strength.")
                }
            },
            new()
            {
                Title = "Flow",
                Settings = new Setting[]
                {
                    new("_FlowCycle", "Flow Cycle (Seconds)",
                        "Length of one flow cycle. Shorter cycles move faster but can pulse."),
                    new("_FastSpeed", "Fast Water Speed (m/s)", "Flow speed where the water counts as fast water."),
                    new("_FastFoam", "Fast Water Foam", "Foam on fast water.")
                }
            },
            new()
            {
                Title = "Foam",
                Settings = new Setting[]
                {
                    new("_FoamColor", "Foam Color", "Color of the surface foam."),
                    new("_ShoreFoam", "Shore Foam", "Amount of foam along the shore."),
                    new("_ShoreFoamWidth", "Shore Foam Width (Meters)", "Width of the foam band along the shore."),
                    new("_ContactFoam", "Contact Foam", "Amount of foam where rocks and objects touch the water."),
                    new("_CrestFoam", "Crest Foam", "Amount of foam on the wave crests."),
                    new("_SubFoam", "Underwater Foam", "Amount of foam just under the surface.")
                }
            },
            new()
            {
                Title = "Ocean Waves",
                Toggle = "_OceanWaves",
                Keyword = "_OCEAN_WAVES",
                Settings = new Setting[]
                {
                    new("_OceanCrestHeight", "Crest Height (Meters)", "Wave height where the crest glow and the foam are full."),
                    new("_ShoreWaveHeight", "Shore Wave Height (Meters)", "Height of the waves that run onto the shore."),
                    new("_SwashHeight", "Swash Height (Meters)", "How far up the beach the water runs after a wave.")
                }
            },
            new()
            {
                Title = "Waterfall Sheet",
                Toggle = "_WaterFall",
                Keyword = "_WATER_FALL",
                Settings = new Setting[]
                {
                    new("_FallAeratedColor", "White Water Color", "Color of the water that is full of air."),
                    new("_FallTranslucencyColor", "Backlight Color", "Color of the sunlight through the sheet."),
                    new("_FallNormalStrength", "Surface Detail", "Strength of the streaks and ripples on the sheet."),
                    new("_FallFoamShadow", "Foam Shadow", "Darkness between the foam clumps.")
                }
            }
        };

        private static readonly HashSet<string> Grouped = CollectGrouped();

        // Unity calls this when a material loads and when a value changes in the inspector, so a new normal map gets
        // its slope statistics at once.
        public override void ValidateMaterial(Material material)
        {
            LoogaWaterNormalVariance.Apply(material);
        }

        public override void OnGUI(MaterialEditor materialEditor, MaterialProperty[] properties)
        {
            // One line for vector fields, so vectors do not leave an empty line under them.
            bool wideMode = EditorGUIUtility.wideMode;
            EditorGUIUtility.wideMode = true;

            foreach (Group group in Groups)
            {
                DrawGroup(materialEditor, properties, group);
            }

            EditorGUILayout.Space();
            bool showAll = EditorPrefs.GetBool(ShowAllKey, false);
            bool newShowAll = EditorGUILayout.ToggleLeft(new GUIContent("Show All Settings",
                "Shows the settings that are rarely changed."), showAll);
            if (newShowAll != showAll)
            {
                EditorPrefs.SetBool(ShowAllKey, newShowAll);
            }
            if (newShowAll)
            {
                LoogaGUILayout.Foldout("All Settings", StateKey + "AllSettings", true,
                    () => DrawRemaining(materialEditor, properties));
            }

            EditorGUILayout.Space();
            materialEditor.RenderQueueField();
            materialEditor.EnableInstancingField();
            EditorGUIUtility.wideMode = wideMode;
        }

        private static void DrawGroup(MaterialEditor editor, MaterialProperty[] properties, Group group)
        {
            string key = StateKey + group.Title;
            if (group.Toggle == null)
            {
                LoogaGUILayout.Foldout(group.Title, key, group.Open, () => DrawSettings(editor, properties, group));
                return;
            }

            MaterialProperty toggle = FindProperty(group.Toggle, properties, false);
            if (toggle == null) return;

            bool enabled = toggle.floatValue > 0.5f;
            bool expanded = EditorPrefs.GetBool(key, group.Open);
            expanded = LoogaGUILayout.ToggleFoldout(group.Title, enabled, expanded,
                () => DrawSettings(editor, properties, group), out bool newEnabled);
            EditorPrefs.SetBool(key, expanded);
            if (newEnabled != enabled)
            {
                SetKeywordToggle(editor, toggle, group.Keyword, newEnabled);
            }
        }

        private static void DrawSettings(MaterialEditor editor, MaterialProperty[] properties, Group group)
        {
            foreach (Setting setting in group.Settings)
            {
                MaterialProperty property = FindProperty(setting.Name, properties, false);
                if (property == null) continue;

                DrawProperty(editor, property, new GUIContent(setting.Label, setting.Tooltip));
            }
        }

        // The visible properties that no group shows, under the label of the shader.
        private static void DrawRemaining(MaterialEditor editor, MaterialProperty[] properties)
        {
            foreach (MaterialProperty property in properties)
            {
                bool hidden = (property.propertyFlags & ShaderPropertyFlags.HideInInspector) != 0;
                if (hidden || Grouped.Contains(property.name)) continue;

                DrawProperty(editor, property, new GUIContent(property.displayName));
            }
        }

        private static void DrawProperty(MaterialEditor editor, MaterialProperty property, GUIContent label)
        {
            if (property.propertyType == ShaderPropertyType.Texture)
            {
                editor.TexturePropertySingleLine(label, property);
            }
            else if (property.propertyType == ShaderPropertyType.Vector)
            {
                DrawVector(property, label);
            }
            else
            {
                editor.ShaderProperty(property, label);
            }
        }

        // One line per vector. The material editor field reserves a second line. Absorption uses only RGB.
        private static void DrawVector(MaterialProperty property, GUIContent label)
        {
            EditorGUI.showMixedValue = property.hasMixedValue;
            EditorGUI.BeginChangeCheck();
            Vector4 value = property.vectorValue;
            if (property.name == "_Absorption")
            {
                Vector3 rgb = EditorGUILayout.Vector3Field(label, value);
                value = new Vector4(rgb.x, rgb.y, rgb.z, value.w);
            }
            else
            {
                value = EditorGUILayout.Vector4Field(label, value);
            }
            if (EditorGUI.EndChangeCheck())
            {
                property.vectorValue = value;
            }
            EditorGUI.showMixedValue = false;
        }

        // Sets the toggle property and its shader keyword on every selected material, with undo.
        private static void SetKeywordToggle(MaterialEditor editor, MaterialProperty toggle, string keyword, bool enabled)
        {
            editor.RegisterPropertyChangeUndo(toggle.displayName);
            toggle.floatValue = enabled ? 1f : 0f;
            foreach (Object target in editor.targets)
            {
                if (target is not Material material) continue;

                if (enabled)
                {
                    material.EnableKeyword(keyword);
                }
                else
                {
                    material.DisableKeyword(keyword);
                }
            }
        }

        private static HashSet<string> CollectGrouped()
        {
            var names = new HashSet<string>();
            foreach (Group group in Groups)
            {
                if (group.Toggle != null) names.Add(group.Toggle);
                foreach (Setting setting in group.Settings)
                {
                    names.Add(setting.Name);
                }
            }
            return names;
        }
    }
}
