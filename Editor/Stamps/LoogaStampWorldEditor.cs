using System.Diagnostics;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    [CustomEditor(typeof(LoogaStampWorld))]
    internal sealed class LoogaStampWorldEditor : LoogaEditor
    {
        private string _lastRebuild;

        public override void OnInspectorGUI()
        {
            serializedObject.UpdateIfRequiredOrScript();
            LoogaBanner.DrawFor(target.GetType());
            DrawLoogaProperty("_terrains");
            if (DrawLoogaProperty("_colliderArea").objectReferenceValue)
            {
                DrawLoogaProperty("_colliderAreaMargin");
            }
            serializedObject.ApplyModifiedProperties();

            var world = (LoogaStampWorld)target;
            EditorGUILayout.Space();
            if (!world.UpdateInEditor)
            {
                DrawUpdatesOff(world);
            }
            using (new EditorGUI.DisabledScope(world.Terrains.Count == 0))
            {
                if (GUILayout.Button(new GUIContent("Rebuild Terrain", "Makes the heights, textures and objects of all " +
                        "terrains again from the stamps. The editor does not respond until it is done.")))
                {
                    Rebuild(world);
                }
            }
            if (!string.IsNullOrEmpty(_lastRebuild))
            {
                EditorGUILayout.HelpBox(_lastRebuild, MessageType.Info);
            }
        }

        private static void DrawUpdatesOff(LoogaStampWorld world)
        {
            EditorGUILayout.HelpBox("A script turned the live updates of this world off. Changes of stamps do not show.",
                MessageType.Warning);
            if (!GUILayout.Button("Turn Live Updates On")) return;
            Undo.RecordObject(world, "Turn live updates on");
            world.SetUpdateInEditor(true);
            EditorUtility.SetDirty(world);
        }

        // No undo record: a full copy of every heightmap costs too much memory. The stamps are the source data.
        private void Rebuild(LoogaStampWorld world)
        {
            Stopwatch timer = Stopwatch.StartNew();
            world.RebuildHeights();
            world.RebuildTextures();
            world.RebuildPlacements();
            _lastRebuild = "Rebuilt " + world.Terrains.Count + " terrains in " +
                (timer.ElapsedMilliseconds / 1000f).ToString("F1") + " s.";
        }
    }
}
