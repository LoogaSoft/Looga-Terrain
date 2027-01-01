using System;
using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// A list of noise levels with a preview of each level. A level is a noise that the stamp already has: the list shows it
    /// when its type is not None. The list starts empty, and a removed level keeps its values.
    /// </summary>
    internal static class StampNoiseList
    {
        private const float ButtonWidth = 22f;
        private const float LabelWidth = 76f;
        private const float IndentWidth = 15f;

        /// <summary>One noise of a stamp.</summary>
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

        internal static void Draw(GUIContent title, params Level[] levels)
        {
            int indent = EditorGUI.indentLevel;
            EditorGUILayout.Space(2f);
            EditorGUILayout.BeginHorizontal();
            GUILayout.Space(indent * IndentWidth);
            EditorGUI.indentLevel = 0;
            EditorGUILayout.BeginVertical(LoogaEditorFoldouts.FoldoutBoxStyle);
            DrawHeader(title, levels);
            foreach (Level level in levels)
            {
                if (level.IsUsed)
                {
                    DrawLevel(level);
                }
            }
            EditorGUILayout.EndVertical();
            EditorGUILayout.EndHorizontal();
            EditorGUI.indentLevel = indent;
            EditorGUILayout.Space(2f);
        }

        /// <summary>Puts the first free level in use.</summary>
        internal static void Add(IEnumerable<Level> levels)
        {
            foreach (Level level in levels)
            {
                if (level.IsUsed) continue;
                level.Type.intValue = (int)StampNoiseType.Fbm;
                return;
            }
        }

        internal static void Remove(in Level level)
        {
            level.Type.intValue = (int)StampNoiseType.None;
        }

        private static void DrawHeader(GUIContent title, Level[] levels)
        {
            Rect row = EditorGUILayout.GetControlRect();
            var button = new Rect(row.xMax - ButtonWidth, row.y, ButtonWidth, row.height);
            EditorGUI.LabelField(new Rect(row.x, row.y, row.width - ButtonWidth, row.height), title);
            bool isFull = levels.All(level => level.IsUsed);
            string tooltip = !isFull ? "Add a level of noise"
                : levels.Length == 1 ? "This noise has one level." : $"This noise has {levels.Length} levels at most.";
            using (new EditorGUI.DisabledScope(isFull))
            {
                if (GUI.Button(button, new GUIContent("+", tooltip), EditorStyles.miniButton))
                {
                    Add(levels);
                    // The layout of this event does not have the new level.
                    GUIUtility.ExitGUI();
                }
            }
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
