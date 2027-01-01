using System.Collections.Generic;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>Shows the place count of a height stamp with child places and adds places.</summary>
    [CustomEditor(typeof(LoogaHeightStamp))]
    internal sealed class LoogaHeightStampEditor : StampEditor
    {
        private static readonly Vector3 NewPlaceSize = new Vector3(100f, 20f, 100f);

        private readonly List<LoogaStampPlace> _places = new();

        public override void OnInspectorGUI()
        {
            base.OnInspectorGUI();
            var stamp = (LoogaHeightStamp)target;
            if (!stamp.ChildPlaces) return;

            EditorGUILayout.Space();
            stamp.GetPlaces(_places);
            EditorGUILayout.LabelField("Places", _places.Count.ToString());
            if (GUILayout.Button(new GUIContent("Add Place", "Adds a place at the centre of the Scene view, with the size " +
                    "of the last place. Move, turn or scale the new object.")))
            {
                Vector3 size = _places.Count > 0 ? _places[_places.Count - 1].transform.lossyScale : NewPlaceSize;
                Selection.activeGameObject = AddPlace(stamp.transform, size);
            }
        }

        protected override bool IsShown(string name)
        {
            return name switch
            {
                "_mipBias" => Has("_detailSize", size => size.floatValue <= 0f),
                "_falloffApply" => CanSink(),
                "_sinkDepth" => CanSink() && Has("_falloffApply", apply => apply.intValue == (int)FalloffApply.Sink),
                "_useAreaProfile" => HasAreaFalloff(),
                "_areaProfile" => HasAreaFalloff() && IsOn("_useAreaProfile"),
                _ => true
            };
        }

        protected override void DrawSetting(string name)
        {
            base.DrawSetting(name);
            if (name == "_tilt")
            {
                StampPreview.DrawHeight((LoogaHeightStamp)target, serializedObject);
            }
        }

        private bool CanSink()
        {
            return Has("_mode", mode => mode.intValue != (int)HeightCombineMode.Override);
        }

        private bool HasAreaFalloff()
        {
            return Has("_falloff", falloff => (FalloffShape)falloff.FindPropertyRelative("_shape").intValue is
                FalloffShape.SplineArea or FalloffShape.WaterArea);
        }

        private static GameObject AddPlace(Transform parent, Vector3 size)
        {
            var place = new GameObject(GameObjectUtility.GetUniqueNameForSibling(parent, "Place"));
            place.transform.SetPositionAndRotation(StampSceneView.GroundAtCentre(), Quaternion.identity);
            place.transform.localScale = size;
            place.transform.SetParent(parent, true);
            place.AddComponent<LoogaStampPlace>();
            Undo.RegisterCreatedObjectUndo(place, "Add place");
            return place;
        }
    }
}
