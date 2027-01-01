using System.Collections.Generic;
using LoogaSoft.Inspector.Editor;
using LoogaSoft.Terrain.Water;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>
    /// Inspector of a river shape: Read Valley and Rebuild buttons, and a summary of the reaches of the last rebuild.
    /// </summary>
    [CustomEditor(typeof(LoogaRiverShape))]
    internal sealed class LoogaRiverShapeEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            serializedObject.Update();
            LoogaGUILayout.PropertyFields(serializedObject);
            serializedObject.ApplyModifiedProperties();
            var shape = (LoogaRiverShape)target;

            EditorGUILayout.Space();
            using (new EditorGUILayout.HorizontalScope())
            {
                if (GUILayout.Button(new GUIContent("Read Valley", "Read the valley width along the centre line.")))
                {
                    Undo.RecordObject(shape, "Read River Valley");
                    shape.ReadValley();
                    EditorUtility.SetDirty(shape);
                }
                if (GUILayout.Button(new GUIContent("Rebuild", "Write the water spline and the stamp splines.")))
                {
                    RecordOutputs(shape);
                    shape.Rebuild();
                }
            }
            if (!shape.HasValley)
            {
                EditorGUILayout.LabelField("No valley widths for this centre line. The drop is shared evenly.",
                    EditorStyles.wordWrappedMiniLabel);
            }
            Summary(shape.Profile);
        }

        private static void RecordOutputs(LoogaRiverShape shape)
        {
            var objects = new List<Object> { shape };
            if (shape.Body) objects.Add(shape.Body);
            if (shape.Floor) objects.Add(shape.Floor);
            if (shape.Bed) objects.Add(shape.Bed);
            if (shape.Guard) objects.Add(shape.Guard);
            foreach (Component output in new Component[] { shape.Body, shape.Floor, shape.Bed })
            {
                if (output && output.TryGetComponent(out UnityEngine.Splines.SplineContainer container))
                {
                    objects.Add(container);
                }
            }
            Undo.RecordObjects(objects.ToArray(), "Rebuild River Shape");
        }

        private static void Summary(RiverProfile profile)
        {
            if (profile == null || profile.Reaches.Count == 0) return;

            var counts = new int[5];
            var lengths = new float[5];
            float highest = 0f;
            foreach (RiverProfile.Reach reach in profile.Reaches)
            {
                counts[(int)reach.Kind]++;
                lengths[(int)reach.Kind] += reach.End - reach.Start;
                highest = Mathf.Max(highest, reach.Drop);
            }
            string text = "";
            for (int kind = 0; kind < counts.Length; kind++)
            {
                text += (RiverReach)kind + ": " + counts[kind] + " (" + lengths[kind].ToString("F0") + " m)\n";
            }
            text += "Highest drop: " + highest.ToString("F2") + " m";
            EditorGUILayout.LabelField(text, EditorStyles.wordWrappedMiniLabel);
        }
    }
}
