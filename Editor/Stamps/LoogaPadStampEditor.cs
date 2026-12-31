using System.Collections.Generic;
using LoogaSoft.Inspector.Editor;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>Shows the pad count of a pad stamp and adds pads. The menu item makes a complete pad object.</summary>
    [CustomEditor(typeof(LoogaPadStamp))]
    internal sealed class LoogaPadStampEditor : LoogaEditor
    {
        private const float NewPadSize = 40f;

        private readonly List<SplineContainer> _pads = new();

        public override void OnInspectorGUI()
        {
            base.OnInspectorGUI();
            var stamp = (LoogaPadStamp)target;
            EditorGUILayout.Space();
            if (!stamp.Area)
            {
                EditorGUILayout.HelpBox("Set a spline area. It holds the outlines of the pads.", MessageType.Info);
                return;
            }
            stamp.Area.GetOutlines(_pads);
            EditorGUILayout.LabelField("Pads", _pads.Count.ToString());
            using (new EditorGUI.DisabledScope(!stamp.Area.ChildOutlines))
            {
                if (GUILayout.Button(new GUIContent("Add Pad", "Adds a square pad at the centre of the Scene view. Move " +
                        "the new object, or edit its spline.")))
                {
                    Selection.activeGameObject = AddPad(stamp.Area.transform);
                }
            }
        }

        [MenuItem("GameObject/Looga/Pads", false, 10)]
        private static void Create(MenuCommand command)
        {
            if (command.context && command.context != Selection.activeObject) return;
            var pads = new GameObject("Pads");
            GameObjectUtility.SetParentAndAlign(pads, command.context as GameObject);
            var area = pads.AddComponent<LoogaSplineArea>();
            area.Set(null, 1024, 12f, false);
            area.SetChildOutlines(true);
            pads.AddComponent<LoogaPadStamp>().Set(area, 10f);
            var texture = pads.AddComponent<LoogaTextureStamp>();
            texture.Falloff.SetShape(FalloffShape.SplineArea, new Vector2(0.8f, 1f), FalloffEasing.Linear);
            texture.Falloff.SetSplineArea(area, 6f, 6f);
            var clear = pads.AddComponent<LoogaClearStamp>();
            clear.Falloff.SetShape(FalloffShape.SplineArea, new Vector2(0.8f, 1f), FalloffEasing.Linear);
            clear.Falloff.SetSplineArea(area, 2f, 4f);
            Undo.RegisterCreatedObjectUndo(pads, "Create pads");
            AddPad(pads.transform);
            Selection.activeGameObject = pads;
        }

        private static GameObject AddPad(Transform parent)
        {
            var pad = new GameObject(GameObjectUtility.GetUniqueNameForSibling(parent, "Pad"));
            pad.transform.SetParent(parent, false);
            pad.transform.SetPositionAndRotation(GroundAtViewCentre(), Quaternion.identity);
            const float half = 0.5f * NewPadSize;
            pad.AddComponent<SplineContainer>().Spline = new Spline(new[]
            {
                new float3(-half, 0f, -half), new float3(-half, 0f, half), new float3(half, 0f, half),
                new float3(half, 0f, -half)
            }, TangentMode.Linear, true);
            Undo.RegisterCreatedObjectUndo(pad, "Add pad");
            return pad;
        }

        // The point that the Scene view looks at, on the terrain below or above it.
        private static Vector3 GroundAtViewCentre()
        {
            SceneView view = SceneView.lastActiveSceneView;
            Vector3 point = view ? view.pivot : Vector3.zero;
            foreach (UnityEngine.Terrain terrain in UnityEngine.Terrain.activeTerrains)
            {
                Vector3 local = point - terrain.transform.position;
                Vector3 size = terrain.terrainData ? terrain.terrainData.size : Vector3.zero;
                if (local.x < 0f || local.z < 0f || local.x > size.x || local.z > size.z) continue;
                point.y = terrain.SampleHeight(point) + terrain.transform.position.y;
                break;
            }
            return point;
        }
    }
}
