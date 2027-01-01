using System;
using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>A feature with settings. It has a switch when <see cref="IsOn"/> is not null.</summary>
    internal sealed class TerrainFeature
    {
        public string Group = string.Empty;
        public string Title;
        public string Tooltip = string.Empty;
        // More words that the search finds.
        public string Keywords = string.Empty;
        public Func<bool> IsOn;
        public Action<bool> Switch;
        public Action Draw;

        internal bool HasSwitch => IsOn != null;
    }

    /// <summary>
    /// A list of features in groups. Each feature has its switch in the list. The settings of the selected feature are below
    /// the list, so the inspector needs no foldouts.
    /// </summary>
    internal static class TerrainFeatureList
    {
        private const float SwitchWidth = 20f;
        private const float NamePadding = 8f;
        private const float InspectorMargin = 40f;
        private const float LineHeight = 1f;
        private static GUIStyle _selectedName;

        /// <summary>Draws the list and the settings of the selected feature.</summary>
        /// <param name="stateKey">The key of the selected feature in the session state.</param>
        internal static void Draw(IReadOnlyList<TerrainFeature> features, string stateKey)
        {
            if (features.Count == 0) return;

            string title = SessionState.GetString(stateKey, string.Empty);
            TerrainFeature selected = features.FirstOrDefault(feature => feature.Title == title) ?? features[0];
            TerrainFeature next = selected;
            float width = features.Max(feature => EditorStyles.label.CalcSize(new GUIContent(feature.Title)).x);
            int columns = EditorGUIUtility.currentViewWidth - InspectorMargin >= 2f * (width + SwitchWidth + NamePadding) ? 2 : 1;
            foreach (IGrouping<string, TerrainFeature> group in features.GroupBy(feature => feature.Group))
            {
                EditorGUILayout.Space();
                EditorGUILayout.LabelField(group.Key, EditorStyles.boldLabel);
                Rect row = default;
                int column = 0;
                foreach (TerrainFeature feature in group)
                {
                    if (column == 0)
                    {
                        row = EditorGUILayout.GetControlRect();
                    }
                    float cellWidth = row.width / columns;
                    var cell = new Rect(row.x + column * cellWidth, row.y, cellWidth, row.height);
                    if (DrawCell(cell, feature, feature == selected))
                    {
                        next = feature;
                    }
                    column = (column + 1) % columns;
                }
            }
            if (next != selected)
            {
                SessionState.SetString(stateKey, next.Title);
                GUIUtility.keyboardControl = 0;
            }

            EditorGUILayout.Space();
            EditorGUI.DrawRect(EditorGUILayout.GetControlRect(false, LineHeight), LoogaEditorStyle.SeparatorColor);
            EditorGUILayout.LabelField(new GUIContent(next.Title, next.Tooltip), EditorStyles.boldLabel);
            DrawSettings(next);
        }

        /// <summary>Draws one feature below its heading, with its switch.</summary>
        internal static void DrawSingle(TerrainFeature feature)
        {
            EditorGUILayout.Space();
            EditorGUILayout.LabelField(new GUIContent(feature.Title, feature.Tooltip), EditorStyles.boldLabel);
            if (feature.HasSwitch)
            {
                bool isOn = feature.IsOn();
                bool next = EditorGUILayout.Toggle(new GUIContent("Enabled", "Turns " + feature.Title + " on or off."), isOn);
                if (next != isOn)
                {
                    feature.Switch(next);
                }
            }
            DrawSettings(feature);
        }

        internal static bool Matches(TerrainFeature feature, string text)
        {
            return feature.Title.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0 ||
                feature.Keywords.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0;
        }

        // The settings of a feature that is off stay visible, so that its name always shows what it does.
        private static void DrawSettings(TerrainFeature feature)
        {
            using (new EditorGUI.DisabledScope(feature.HasSwitch && !feature.IsOn()))
            {
                feature.Draw();
            }
        }

        // The switch and the name of a feature. Returns true when a click selects the feature.
        private static bool DrawCell(Rect cell, TerrainFeature feature, bool isSelected)
        {
            bool isHovered = cell.Contains(Event.current.mousePosition);
            if (isSelected || isHovered)
            {
                EditorGUI.DrawRect(cell, isSelected ? LoogaEditorStyle.SelectionColor : LoogaEditorStyle.ListHoverColor);
            }
            if (Event.current.type == EventType.MouseMove && EditorWindow.mouseOverWindow)
            {
                EditorWindow.mouseOverWindow.Repaint();
            }

            bool isSwitched = false;
            if (feature.HasSwitch)
            {
                bool isOn = feature.IsOn();
                bool next = EditorGUI.Toggle(new Rect(cell.x + 2f, cell.y, SwitchWidth - 2f, cell.height), isOn);
                isSwitched = next != isOn;
                if (isSwitched)
                {
                    feature.Switch(next);
                }
            }
            _selectedName ??= new GUIStyle(EditorStyles.label)
            {
                normal = { textColor = Color.white }, hover = { textColor = Color.white }, active = { textColor = Color.white }
            };
            float indent = feature.HasSwitch ? SwitchWidth : 2f;
            var name = new Rect(cell.x + indent, cell.y, cell.width - indent, cell.height);
            bool isClicked = GUI.Button(name, new GUIContent(feature.Title, feature.Tooltip),
                isSelected ? _selectedName : EditorStyles.label);
            return isClicked || isSwitched;
        }
    }
}
