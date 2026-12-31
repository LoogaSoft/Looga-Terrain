using System.Collections.Generic;
using System.Diagnostics;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    [CustomEditor(typeof(LoogaStampWorld))]
    internal sealed class LoogaStampWorldEditor : LoogaEditor
    {
        // Seconds between two counts of the stamps, because the inspector draws often.
        private const double CountInterval = 0.5;

        private readonly List<UnityEngine.Terrain> _newTerrains = new();
        private readonly List<UnityEngine.Terrain> _outsideTerrains = new();
        private readonly Dictionary<GameObject, bool> _stamps = new();
        private int _activeTerrains;
        private int _activeStamps;
        private double _countTime = double.NegativeInfinity;
        private string _lastRebuild;

        private void OnEnable()
        {
            EditorApplication.hierarchyChanged += Recount;
        }

        private void OnDisable()
        {
            EditorApplication.hierarchyChanged -= Recount;
        }

        public override void OnInspectorGUI()
        {
            LoogaBanner.DrawFor(target.GetType());
            var world = (LoogaStampWorld)target;
            if (Event.current.type == EventType.Layout &&
                EditorApplication.timeSinceStartup - _countTime > CountInterval)
            {
                Count(world);
            }
            EditorGUILayout.LabelField(new GUIContent("Terrains", "The terrains under this object. The stamps make their " +
                "heights, texture layers and details, also of inactive terrains."),
                CountLabel(_activeTerrains, world.Terrains.Count));
            EditorGUILayout.LabelField(new GUIContent("Stamps", "The objects with a stamp under this object. They apply from " +
                "top to bottom in the Hierarchy. Inactive stamps do nothing."), CountLabel(_activeStamps, _stamps.Count));

            EditorGUILayout.Space();
            if (_newTerrains.Count > 0) DrawNewTerrains(world);
            if (_outsideTerrains.Count > 0) DrawOutsideTerrains(world);
            if (!world.UpdateInEditor) DrawUpdatesOff(world);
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

        [MenuItem("GameObject/Looga/Stamp World", false, 9)]
        private static void Create(MenuCommand command)
        {
            // Unity calls the command one time for each selected object.
            if (command.context && command.context != Selection.activeObject) return;
            Transform[] selection = Selection.transforms;
            var world = new GameObject("Stamp World");
            StageUtility.PlaceGameObjectInCurrentStage(world);
            Transform terrains = new GameObject("Terrains").transform;
            terrains.SetParent(world.transform, false);
            new GameObject("Stamps").transform.SetParent(world.transform, false);
            world.AddComponent<LoogaStampWorld>();
            Undo.RegisterCreatedObjectUndo(world, "Create stamp world");
            foreach (Transform selected in selection)
            {
                if (!selected.TryGetComponent(out UnityEngine.Terrain _)) continue;
                Undo.SetTransformParent(selected, terrains, "Create stamp world");
            }
            Selection.activeGameObject = world;
        }

        private void Recount()
        {
            _countTime = double.NegativeInfinity;
            Repaint();
        }

        private static GUIContent CountLabel(int active, int total)
        {
            return new GUIContent(active + " active | " + (total - active) + " inactive");
        }

        private void Count(LoogaStampWorld world)
        {
            _countTime = EditorApplication.timeSinceStartup;
            world.GetStampObjects(_stamps);
            _activeStamps = 0;
            foreach (bool active in _stamps.Values)
            {
                if (active) _activeStamps++;
            }
            _activeTerrains = 0;
            foreach (UnityEngine.Terrain terrain in world.Terrains)
            {
                if (terrain && terrain.isActiveAndEnabled) _activeTerrains++;
            }
            world.GetNewTerrains(_newTerrains);
            world.GetOutsideTerrains(_outsideTerrains);
        }

        private void DrawNewTerrains(LoogaStampWorld world)
        {
            bool one = _newTerrains.Count == 1;
            EditorGUILayout.HelpBox((one ? "1 new terrain is" : _newTerrains.Count + " new terrains are") + " under this " +
                "object. The stamps replace the heights, texture layers and details that " + (one ? "it has" : "they have") +
                ". You cannot undo that.", MessageType.Warning);
            if (!GUILayout.Button(one ? "Add 1 Terrain" : "Add " + _newTerrains.Count + " Terrains")) return;
            Undo.RecordObject(world, "Add terrains");
            world.AddTerrains(_newTerrains);
            Changed(world);
        }

        private void DrawOutsideTerrains(LoogaStampWorld world)
        {
            bool one = _outsideTerrains.Count == 1;
            EditorGUILayout.HelpBox((one ? "1 terrain of this world is" : _outsideTerrains.Count + " terrains of this world " +
                "are") + " not under this object now. The stamps change " + (one ? "it" : "them") + " again when " +
                (one ? "it is" : "they are") + " back.", MessageType.Info);
            using var row = new EditorGUILayout.HorizontalScope();
            if (GUILayout.Button("Move Back"))
            {
                foreach (UnityEngine.Terrain terrain in _outsideTerrains)
                {
                    Undo.SetTransformParent(terrain.transform, world.TerrainParent, "Move terrains back");
                }
                Recount();
            }
            if (GUILayout.Button("Forget"))
            {
                Undo.RecordObject(world, "Forget terrains");
                world.ForgetOutsideTerrains();
                Changed(world);
            }
        }

        private void Changed(LoogaStampWorld world)
        {
            EditorUtility.SetDirty(world);
            PrefabUtility.RecordPrefabInstancePropertyModifications(world);
            Recount();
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
