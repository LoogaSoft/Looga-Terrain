using UnityEditor;

namespace LoogaSoft.Terrain.Editor
{
    [CustomEditor(typeof(TerrainWaterCamera))]
    internal sealed class TerrainWaterCameraEditor : UnityEditor.Editor
    {
        public override void OnInspectorGUI()
        {
            var camera = (TerrainWaterCamera)target;
            EditorGUILayout.LabelField("Gives the water the depth and color textures of this camera. Turn it off to restore the " +
                "earlier camera options.", EditorStyles.wordWrappedMiniLabel);
            if (!string.IsNullOrEmpty(camera.Diagnostic))
            {
                EditorGUILayout.HelpBox(camera.Diagnostic, MessageType.Warning);
            }
        }
    }
}
