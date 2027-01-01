using System.Collections.Generic;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>Shows the count of child splines of a spline path and adds child splines.</summary>
    [CustomEditor(typeof(LoogaSplinePath))]
    internal sealed class LoogaSplinePathEditor : StampEditor
    {
        private const float NewSplineLength = 40f;

        private readonly List<LoogaPathSpline> _children = new();

        public override void OnInspectorGUI()
        {
            base.OnInspectorGUI();
            var path = (LoogaSplinePath)target;
            if (!path.ChildSplines) return;

            EditorGUILayout.Space();
            path.GetChildSplines(_children);
            EditorGUILayout.LabelField("Child Splines", _children.Count.ToString());
            if (GUILayout.Button(new GUIContent("Add Spline", "Adds a straight spline at the centre of the Scene view. Move " +
                    "the new object, or edit its spline.")))
            {
                Selection.activeGameObject = AddSpline(path.transform);
            }
        }

        protected override bool IsShown(string name)
        {
            return name switch
            {
                "_trench" => Has("_useTrenchCurve", curve => !curve.boolValue),
                "_trenchCurve" => IsOn("_useTrenchCurve"),
                _ => true
            };
        }

        private static GameObject AddSpline(Transform parent)
        {
            var child = new GameObject(GameObjectUtility.GetUniqueNameForSibling(parent, "Path Spline"));
            child.transform.SetParent(parent, false);
            child.transform.SetPositionAndRotation(StampSceneView.GroundAtCentre(), Quaternion.identity);
            const float half = 0.5f * NewSplineLength;
            child.AddComponent<SplineContainer>().Spline = new Spline(new[]
            {
                new float3(-half, 0f, 0f), new float3(half, 0f, 0f)
            }, TangentMode.AutoSmooth);
            child.AddComponent<LoogaPathSpline>();
            Undo.RegisterCreatedObjectUndo(child, "Add path spline");
            return child;
        }
    }
}
