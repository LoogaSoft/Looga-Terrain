using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>Shows the group and the saved data of one terrain. The settings are on the main control.</summary>
    [CustomEditor(typeof(LoogaTerrainTile)), CanEditMultipleObjects]
    internal sealed class LoogaTerrainTileEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            LoogaBanner.DrawFor(target.GetType());
            var tile = (LoogaTerrainTile)target;
            LoogaTerrain world = tile.World;
            serializedObject.Update();
            using (new EditorGUI.DisabledScope(true))
            {
                EditorGUILayout.ObjectField("Group", world ? world.FindGroup(tile.transform)?.Root : null, typeof(Transform), true);
            }
            EditorGUILayout.PropertyField(serializedObject.FindProperty("_data.ControlMaps"),
                new GUIContent("Saved Ground Data", "The texture layers of this terrain. Empty: the terrain data holds them."));
            // Only a terrain with an exported surface, for example from MicroSplat, has its own materials.
            if (!world || !world.FindSurface(tile.transform))
            {
                EditorGUILayout.PropertyField(serializedObject.FindProperty("_data.SurfaceMaterial"));
                EditorGUILayout.PropertyField(serializedObject.FindProperty("_data.PageProducer"));
            }
            serializedObject.ApplyModifiedProperties();

            if (!world)
            {
                EditorGUILayout.HelpBox("No Looga Terrain controls this terrain. Add the terrain to a group.", MessageType.Warning);
                return;
            }
            string problem = LoogaTerrainEditor.FindProblem(tile);
            if (problem != null)
            {
                EditorGUILayout.HelpBox(problem, MessageType.Warning);
            }
            if (GUILayout.Button("Open Looga Terrain"))
            {
                Selection.activeObject = world.gameObject;
            }
        }
    }
}
