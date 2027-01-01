using System;
using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// A list of noise levels with a preview of each level. The list shows a level when its type is not None. It starts
    /// empty, and a removed level keeps its values. The user can close a list that has levels.
    /// </summary>
    internal static class StampNoiseList
    {
        private const float ButtonWidth = 22f;
        private const float CountWidth = 60f;
        private const float HeaderGap = 6f;
        private const float LabelWidth = 76f;
        private const float IndentWidth = 15f;

        /// <summary>One noise level of a stamp.</summary>
        internal readonly struct Level
        {
            /// <summary>The saved type. None = the level is not in use.</summary>
            internal readonly SerializedProperty Type;
            internal readonly StampNoiseType[] Types;
            internal readonly Action DrawPreview;
            internal readonly Action DrawFields;

            internal Level(SerializedProperty type, StampNoiseType[] types, Action drawPreview, Action drawFields)
            {
                Type = type;
                Types = types;
                DrawPreview = drawPreview;
                DrawFields = drawFields;
            }

            internal bool IsUsed => Type.hasMultipleDifferentValues || Type.intValue != (int)StampNoiseType.None;
        }

        private static GUIStyle _rowStyle;
        private static GUIStyle _countStyle;

        /// <param name="more">The array with the other levels of the noise. It grows when the user adds a level.</param>
        /// <returns>True when the list is open and has levels.</returns>
        internal static bool Draw(GUIContent title, SerializedProperty more, Level[] levels)
        {
            int indent = EditorGUI.indentLevel;
            EditorGUILayout.Space(2f);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(indent * IndentWidth);
            EditorGUI.indentLevel = 0;
            EditorGUILayout.BeginVertical(LoogaEditorFoldouts.FoldoutBoxStyle);
            int count = levels.Count(level => level.IsUsed);
            DrawHeader(title, more, levels, count);
            bool isOpen = count > 0 && more.isExpanded;
            if (isOpen)
            {
                foreach (Level level in levels)
                {
                    if (level.IsUsed)
                    {
                        DrawLevel(level);
                    }
                }
            }
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
            EditorGUI.indentLevel = indent;
            EditorGUILayout.Space(2f);
            return isOpen;
        }

        /// <summary>Puts the first free level in use, or adds a level to the array. Opens the list.</summary>
        internal static void Add(SerializedProperty more, IReadOnlyList<Level> levels)
        {
            more.isExpanded = true;
            foreach (Level level in levels)
            {
                if (level.IsUsed) continue;
                level.Type.intValue = (int)StampNoiseType.Fbm;
                return;
            }
            if (levels.Count >= StampNoise.MostLevels) return;

            // A new level is finer and weaker than the level before it, like the next octave.
            SerializedProperty type = levels[^1].Type;
            // The names of a falloff are "_noiseType" and "_noiseFrequency". Those of a noise are "_type" and "_frequency".
            bool isFalloff = type.name == "_noiseType";
            string prefix = type.propertyPath[..^"type".Length];
            float ValueOf(string name) => type.serializedObject.FindProperty(
                prefix + (isFalloff ? ObjectNames.NicifyVariableName(name) : name)).floatValue;
            float frequency = ValueOf("frequency");
            float amplitude = ValueOf("amplitude");
            float balance = ValueOf("balance");
            int index = more.arraySize;
            more.arraySize = index + 1;
            SerializedProperty added = more.GetArrayElementAtIndex(index);
            added.FindPropertyRelative("_type").intValue = (int)StampNoiseType.Fbm;
            added.FindPropertyRelative("_frequency").floatValue = 2f * frequency;
            added.FindPropertyRelative("_amplitude").floatValue = 0.5f * amplitude;
            added.FindPropertyRelative("_offset").floatValue = 0f;
            added.FindPropertyRelative("_balance").floatValue = balance;
            if (added.FindPropertyRelative("_texture") is not { } texture) return;
            texture.objectReferenceValue = null;
            added.FindPropertyRelative("_textureScaleOffset").vector4Value = new Vector4(1f, 1f, 0f, 0f);
            added.FindPropertyRelative("_textureChannel").intValue = 0;
            added.FindPropertyRelative("_operation").intValue = (int)StampNoiseOperation.Add;
        }

        internal static void Remove(in Level level)
        {
            level.Type.intValue = (int)StampNoiseType.None;
        }

        private static void DrawHeader(GUIContent title, SerializedProperty more, Level[] levels, int count)
        {
            Rect row = EditorGUILayout.GetControlRect();
            var button = new Rect(row.xMax - ButtonWidth, row.y, ButtonWidth, row.height);
            var label = new Rect(row.x, row.y, row.width - ButtonWidth - HeaderGap, row.height);
            if (count > 0)
            {
                DrawFoldout(label, more, count);
                label.xMin += LoogaEditorStyle.FoldoutTriangleSize + HeaderGap;
            }
            EditorGUI.LabelField(label, title);
            bool isFull = levels.Length >= StampNoise.MostLevels && count == levels.Length;
            string tooltip = isFull ? $"A noise has {StampNoise.MostLevels} levels at most." : "Add a level of noise";
            using (new EditorGUI.DisabledScope(isFull))
            {
                if (GUI.Button(button, new GUIContent("+", tooltip), EditorStyles.miniButton))
                {
                    Add(more, levels);
                    // The layout of this event does not have the new level.
                    GUIUtility.ExitGUI();
                }
            }
        }

        // The triangle of the header. A closed list shows how many levels it has.
        private static void DrawFoldout(Rect header, SerializedProperty more, int count)
        {
            Event current = Event.current;
            bool isHovered = header.Contains(current.mousePosition);
            if (isHovered)
            {
                LoogaEditorFoldouts.DrawHoverRect(header);
            }
            if (current.type == EventType.MouseMove && EditorWindow.mouseOverWindow)
            {
                EditorWindow.mouseOverWindow.Repaint();
            }

            // Unity hides the click while a filter is off, but the user must be able to open its noise.
            bool wasEnabled = GUI.enabled;
            GUI.enabled = true;
            if (isHovered && current.type == EventType.MouseDown && current.button == 0)
            {
                more.isExpanded = !more.isExpanded;
                current.Use();
                // The layout of this event has the old rows.
                GUIUtility.ExitGUI();
            }
            GUI.enabled = wasEnabled;

            const float size = LoogaEditorStyle.FoldoutTriangleSize;
            LoogaEditorStyle.DrawFoldoutTriangle(new Rect(header.x, header.y + 0.5f * (header.height - size), size, size),
                more.isExpanded);
            if (more.isExpanded) return;

            _countStyle ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
            GUI.Label(new Rect(header.xMax - CountWidth, header.y, CountWidth, header.height),
                count == 1 ? "1 level" : count + " levels", _countStyle);
        }

        private static void DrawLevel(in Level level)
        {
            _rowStyle ??= new GUIStyle { padding = new RectOffset(5, 5, 5, 5), margin = new RectOffset(0, 0, 2, 2) };
            float labelWidth = EditorGUIUtility.labelWidth;
            Rect background = EditorGUILayout.BeginHorizontal(_rowStyle);
            EditorGUI.DrawRect(background, LoogaEditorStyle.ListRowColor);

            EditorGUILayout.BeginVertical(GUILayout.Width(StampPreview.LevelSize));
            level.DrawPreview();
            EditorGUILayout.EndVertical();
            GUILayout.Space(6f);

            EditorGUILayout.BeginVertical();
            EditorGUIUtility.labelWidth = LabelWidth;
            bool removed = DrawType(level);
            level.DrawFields();
            EditorGUIUtility.labelWidth = labelWidth;
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
            if (removed)
            {
                Remove(level);
                GUIUtility.ExitGUI();
            }
        }

        // True when the user removes the level.
        private static bool DrawType(in Level level)
        {
            Rect row = EditorGUILayout.GetControlRect();
            // A saved type that has no effect here stays visible, so that the user can change it.
            StampNoiseType saved = StampNoise.TypeOf((StampNoiseType)level.Type.intValue);
            StampNoiseType[] types = level.Types.Contains(saved) ? level.Types : level.Types.Append(saved).ToArray();
            StampFields.Enum(new Rect(row.x, row.y, row.width - ButtonWidth - 2f, row.height), level.Type,
                new GUIContent("Type", "The pattern of the noise."), types, NameOf);
            return GUI.Button(new Rect(row.xMax - ButtonWidth, row.y, ButtonWidth, row.height),
                new GUIContent("-", "Remove this level. Its values stay saved."), EditorStyles.miniButton);
        }

        private static string NameOf(StampNoiseType type)
        {
            return type switch
            {
                StampNoiseType.Fbm => "Fractal (FBM)",
                StampNoiseType.Worley => "Cellular (Worley)",
                StampNoiseType.WormFbm => "Worms (Sine FBM)",
                _ => type.ToString()
            };
        }
    }
}
