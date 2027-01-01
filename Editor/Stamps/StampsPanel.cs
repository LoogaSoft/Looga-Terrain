using System;
using System.Collections.Generic;
using System.Diagnostics;
using LoogaSoft.Inspector.Editor;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// The controls of a stamp world: the live updates, all stamps in their folders, new stamps and the rebuild. The Stamps
    /// tab of Looga Terrain shows it. A stamp world without Looga Terrain shows it in its own inspector.
    /// </summary>
    internal sealed class StampsPanel
    {
        // Seconds between two reads of the stamps, because the inspector draws often.
        private const double ReadInterval = 0.5;
        private const float Indent = 14f;
        private const float ToggleWidth = 18f;
        private const float InfoWidth = 130f;
        private const int MostMatches = 50;
        private const string StateKey = "LoogaSoft.Terrain.Stamps.StampsPanel.";

        private readonly LoogaStampWorld _world;
        private readonly Action _repaint;
        private readonly List<UnityEngine.Terrain> _newTerrains = new();
        private readonly List<UnityEngine.Terrain> _outsideTerrains = new();
        private StampTree _tree;
        private double _readTime = double.NegativeInfinity;
        private GUIStyle _infoStyle;

        internal StampsPanel(LoogaStampWorld world, Action repaint)
        {
            _world = world;
            _repaint = repaint;
        }

        /// <summary>False after the stamp world was removed.</summary>
        internal bool HasWorld => _world;

        /// <summary>The number of stamps that apply.</summary>
        internal int ActiveStamps
        {
            get
            {
                Read();
                return _tree.Root.Active;
            }
        }

        /// <summary>Starts to follow the scene.</summary>
        internal void Open()
        {
            EditorApplication.hierarchyChanged += OnHierarchyChanged;
        }

        internal void Close()
        {
            EditorApplication.hierarchyChanged -= OnHierarchyChanged;
        }

        /// <summary>Gets the reason why stamps do not show on the terrain, or null.</summary>
        internal string FindProblem()
        {
            Read();
            if (!_world.isActiveAndEnabled) return "The stamps are off. The terrain keeps its last state.";
            if (!_world.UpdateInEditor) return "Live Update is off. Changes of stamps do not show.";
            if (_newTerrains.Count > 0) return CountTerrains(_newTerrains.Count) + " not in use by the stamps yet.";
            return null;
        }

        internal void Draw()
        {
            Read();
            if (!_world.enabled)
            {
                EditorGUILayout.HelpBox("The stamps are off. The terrain keeps its last state.", MessageType.Warning);
                if (GUILayout.Button("Turn Stamps On"))
                {
                    HierarchySafeUndo.Change(_world, "Turn stamps on", () => _world.enabled = true);
                }
            }
            DrawLiveUpdate();
            if (_newTerrains.Count > 0) DrawNewTerrains();
            if (_outsideTerrains.Count > 0) DrawOutsideTerrains();
            if (_world.Terrains.Count == 0 && _newTerrains.Count == 0)
            {
                EditorGUILayout.HelpBox("The stamps change only the terrains below this object. There are none.",
                    MessageType.Info);
            }

            EditorGUILayout.Space();
            EditorGUILayout.LabelField(_tree.Root.Active + " of " + _tree.Root.Count + " stamps apply to " +
                _world.Terrains.Count + " terrains, from top to bottom.", EditorStyles.wordWrappedMiniLabel);
            foreach (StampTree.Node node in _tree.Root.Children)
            {
                DrawNode(node, 0);
            }
            EditorGUILayout.Space();
            DrawButtons();
        }

        /// <summary>Draws the stamps whose name contains the text. Returns false when there are none.</summary>
        internal bool DrawMatches(string text)
        {
            Read();
            List<StampTree.Node> found = _tree.Find(text);
            for (int index = 0; index < Mathf.Min(found.Count, MostMatches); index++)
            {
                DrawRow(EditorGUILayout.GetControlRect(), found[index], found[index].Kinds);
            }
            if (found.Count > MostMatches)
            {
                EditorGUILayout.LabelField("And " + (found.Count - MostMatches) + " more.", EditorStyles.miniLabel);
            }
            return found.Count > 0;
        }

        private void OnHierarchyChanged()
        {
            _readTime = double.NegativeInfinity;
            _repaint();
        }

        // The layout pass and the repaint pass must see the same stamps.
        private void Read()
        {
            bool old = Event.current?.type == EventType.Layout &&
                EditorApplication.timeSinceStartup - _readTime > ReadInterval;
            if (_tree != null && !old) return;

            _readTime = EditorApplication.timeSinceStartup;
            _tree = new StampTree(_world);
            _world.GetNewTerrains(_newTerrains);
            _world.GetOutsideTerrains(_outsideTerrains);
        }

        #region Stamps
        private void DrawNode(StampTree.Node node, int depth)
        {
            Rect row = EditorGUILayout.GetControlRect();
            if (!node.Object) return;

            row.xMin += depth * Indent;
            bool open = false;
            if (node.Children.Count > 0)
            {
                string key = StateKey + node.Object.GetEntityId();
                bool before = SessionState.GetBool(key, false);
                open = EditorGUI.Foldout(new Rect(row.x, row.y, Indent, row.height), before, GUIContent.none);
                if (open != before)
                {
                    SessionState.SetBool(key, open);
                }
            }
            row.xMin += Indent;
            DrawRow(row, node, node.Children.Count == 0 ? node.Kinds : CountLabel(node));
            if (!open) return;

            foreach (StampTree.Node child in node.Children)
            {
                DrawNode(child, depth + 1);
            }
        }

        private void DrawRow(Rect row, StampTree.Node node, string info)
        {
            if (!node.Object) return;

            bool active = node.Object.activeSelf;
            if (EditorGUI.Toggle(new Rect(row.x, row.y, ToggleWidth, row.height), active) != active)
            {
                Undo.RecordObject(node.Object, (active ? "Turn off " : "Turn on ") + node.Object.name);
                node.Object.SetActive(!active);
            }
            row.xMin += ToggleWidth;
            _infoStyle ??= new GUIStyle(EditorStyles.miniLabel) { alignment = TextAnchor.MiddleRight };
            GUI.Label(new Rect(row.xMax - InfoWidth, row.y, InfoWidth, row.height), info, _infoStyle);
            row.xMax -= InfoWidth;
            // A stamp in a folder that is off looks off too.
            Color color = GUI.color;
            if (!node.Object.activeInHierarchy)
            {
                GUI.color = color * new Color(1f, 1f, 1f, 0.5f);
            }
            if (GUI.Button(row, new GUIContent(node.Object.name, "Selects the object."), EditorStyles.label))
            {
                Selection.activeGameObject = node.Object;
                EditorGUIUtility.PingObject(node.Object);
            }
            GUI.color = color;
        }

        private static string CountLabel(StampTree.Node node)
        {
            return node.Active == node.Count ? node.Count.ToString() : node.Active + " of " + node.Count;
        }
        #endregion

        #region World
        private void DrawLiveUpdate()
        {
            bool live = _world.UpdateInEditor;
            var label = new GUIContent("Live Update", "The terrain changes at once when you change a stamp. Off: the changes " +
                "wait until you turn it on again or press Rebuild Stamps.");
            if (EditorGUILayout.Toggle(label, live) == live) return;

            HierarchySafeUndo.Change(_world, "Change Live Update", () => _world.SetUpdateInEditor(!live));
        }

        private void DrawNewTerrains()
        {
            bool one = _newTerrains.Count == 1;
            EditorGUILayout.HelpBox(CountTerrains(_newTerrains.Count) + " new under this object. The stamps replace the " +
                "heights, texture layers and details that " + (one ? "it has" : "they have") + ". You cannot undo that.",
                MessageType.Warning);
            if (!GUILayout.Button(one ? "Add 1 Terrain" : "Add " + _newTerrains.Count + " Terrains")) return;

            HierarchySafeUndo.Change(_world, "Add terrains", () => _world.AddTerrains(_newTerrains));
            OnHierarchyChanged();
        }

        private void DrawOutsideTerrains()
        {
            EditorGUILayout.HelpBox(CountTerrains(_outsideTerrains.Count) + " not under this object now. The stamps change " +
                (_outsideTerrains.Count == 1 ? "it again when it is back." : "them again when they are back."),
                MessageType.Info);
            using var row = new EditorGUILayout.HorizontalScope();
            if (GUILayout.Button("Move Back"))
            {
                foreach (UnityEngine.Terrain terrain in _outsideTerrains)
                {
                    Undo.SetTransformParent(terrain.transform, _world.TerrainParent, "Move terrains back");
                }
                OnHierarchyChanged();
            }
            if (GUILayout.Button("Forget"))
            {
                HierarchySafeUndo.Change(_world, "Forget terrains", _world.ForgetOutsideTerrains);
                OnHierarchyChanged();
            }
        }

        private void DrawButtons()
        {
            using var row = new EditorGUILayout.HorizontalScope();
            var add = new GUIContent("Add Stamp", "Makes a new stamp at the center of the Scene view.");
            Rect place = GUILayoutUtility.GetRect(add, EditorStyles.popup);
            if (EditorGUI.DropdownButton(place, add, FocusType.Keyboard))
            {
                ShowKinds(place);
            }
            using (new EditorGUI.DisabledScope(_world.Terrains.Count == 0))
            {
                if (GUILayout.Button(new GUIContent("Rebuild Stamps", "Makes the heights, textures and objects of all " +
                        "terrains again from the stamps. The editor does not respond until it is done.")))
                {
                    Rebuild();
                }
            }
        }

        private void ShowKinds(Rect place)
        {
            var menu = new GenericMenu();
            foreach (string kind in StampCreator.Kinds)
            {
                menu.AddItem(new GUIContent(kind), false, () => StampCreator.Create(kind, StampCreator.FindFolder(_world)));
            }
            menu.DropDown(place);
        }

        // No undo record: a full copy of every heightmap costs too much memory. The stamps are the source data.
        private void Rebuild()
        {
            Stopwatch timer = Stopwatch.StartNew();
            _world.RebuildHeights();
            _world.RebuildTextures();
            _world.RebuildPlacements();
            UnityEngine.Debug.Log("Looga Stamps: rebuilt " + _world.Terrains.Count + " terrains in " +
                (timer.ElapsedMilliseconds / 1000f).ToString("F1") + " s.", _world);
        }

        private static string CountTerrains(int count)
        {
            return count == 1 ? "1 terrain is" : count + " terrains are";
        }
        #endregion
    }
}
