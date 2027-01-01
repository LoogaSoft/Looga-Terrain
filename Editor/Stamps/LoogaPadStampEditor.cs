using System.Collections.Generic;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>Shows the pad count of a pad stamp and adds pads. A new stamp gets a complete pad object.</summary>
    [CustomEditor(typeof(LoogaPadStamp))]
    internal sealed class LoogaPadStampEditor : StampEditor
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

        protected override bool IsShown(string name)
        {
            return name != "_noiseSize" || IsAboveZero("_noiseStrength");
        }

        protected override void DrawSetting(string name)
        {
            base.DrawSetting(name);
            if (name == "_noiseSize")
            {
                StampPreview.DrawNoise(Stamp, StampNoiseType.Fbm, ((LoogaPadStamp)target).NoiseParameters, " of the fade");
            }
        }

        /// <summary>Adds a pad stamp with its texture, its clear and one pad to a new object.</summary>
        internal static void Build(GameObject pads)
        {
            pads.transform.localScale = Vector3.one;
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
            AddPad(pads.transform);
        }

        private static GameObject AddPad(Transform parent)
        {
            var pad = new GameObject(GameObjectUtility.GetUniqueNameForSibling(parent, "Pad"));
            pad.transform.SetParent(parent, false);
            pad.transform.SetPositionAndRotation(StampSceneView.GroundAtCentre(), Quaternion.identity);
            const float half = 0.5f * NewPadSize;
            pad.AddComponent<SplineContainer>().Spline = new Spline(new[]
            {
                new float3(-half, 0f, -half), new float3(-half, 0f, half), new float3(half, 0f, half),
                new float3(half, 0f, -half)
            }, TangentMode.Linear, true);
            Undo.RegisterCreatedObjectUndo(pad, "Add pad");
            return pad;
        }
    }
}
