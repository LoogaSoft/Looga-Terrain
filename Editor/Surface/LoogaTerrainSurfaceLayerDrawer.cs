using System.Globalization;
using LoogaSoft.Inspector.Editor;
using LoogaSoft.Terrain.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Surface.Editor
{
    /// <summary>
    /// Shows a layer of a terrain surface as one row of the layer list: its terrain layer and a button that opens its
    /// settings in the Layers tab.
    /// </summary>
    [CustomPropertyDrawer(typeof(LoogaTerrainSurface.Layer))]
    internal sealed class LoogaTerrainSurfaceLayerDrawer : PropertyDrawer
    {
        private const float LabelWidth = 60f;
        private const float ButtonWidth = 40f;
        private const float Gap = 4f;

        public override float GetPropertyHeight(SerializedProperty property, GUIContent label)
        {
            return EditorGUIUtility.singleLineHeight;
        }

        public override void OnGUI(Rect position, SerializedProperty property, GUIContent label)
        {
            string path = property.propertyPath;
            int index = int.Parse(path[(path.LastIndexOf('[') + 1)..^1], CultureInfo.InvariantCulture);
            var field = new Rect(position.x, position.y, position.width - ButtonWidth - Gap, position.height);
            // The label is always short, so the name of the terrain layer gets the space.
            float labelWidth = EditorGUIUtility.labelWidth;
            EditorGUIUtility.labelWidth = LabelWidth;
            LoogaGUI.PropertyField(field, property.FindPropertyRelative("_terrainLayer"), new GUIContent("Layer " + index));
            EditorGUIUtility.labelWidth = labelWidth;
            var button = new Rect(field.xMax + Gap, position.y, ButtonWidth, position.height);
            if (GUI.Button(button, new GUIContent("Edit", "Opens this layer in the Layers tab."), EditorStyles.miniButton))
            {
                LoogaTerrainSurfaceEditor.SelectLayer((LoogaTerrainSurface)property.serializedObject.targetObject, index);
                LoogaTerrainEditor.ShowLayers();
            }
        }
    }
}
