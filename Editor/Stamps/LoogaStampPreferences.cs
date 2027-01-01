using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Stamp settings of this computer (Preferences > LoogaSoft > Stamps): the GPU memory for cached fields. They depend on
    /// the graphics card, so they are not part of a scene.
    /// </summary>
    [InitializeOnLoad]
    internal static class LoogaStampPreferences
    {
        internal const string Path = "Preferences/LoogaSoft/Stamps";
        private const string DistanceKey = "LoogaSoft.Stamps.DistanceFieldBudget";
        private const string WaterKey = "LoogaSoft.Stamps.WaterFieldBudget";
        private static readonly int[] Sizes = { 64, 128, 256, 512, 1024 };
        private static readonly GUIContent[] SizeLabels =
        {
            new GUIContent("64 MB"), new GUIContent("128 MB"), new GUIContent("256 MB"), new GUIContent("512 MB"),
            new GUIContent("1024 MB")
        };

        static LoogaStampPreferences()
        {
            LoogaStampWorld.DistanceFieldBudget = EditorPrefs.GetInt(DistanceKey, LoogaStampWorld.DistanceFieldBudget);
            LoogaStampWorld.WaterFieldBudget = EditorPrefs.GetInt(WaterKey, LoogaStampWorld.WaterFieldBudget);
        }

        [SettingsProvider]
        private static SettingsProvider CreateProvider()
        {
            return new SettingsProvider(Path, SettingsScope.User)
            {
                label = "Stamps",
                guiHandler = _ => Draw(),
                keywords = new[] { "Looga", "Stamps", "Spline", "Distance", "Water", "Memory", "Cache" }
            };
        }

        private static void Draw()
        {
            EditorGUILayout.Space(4f);
            EditorGUILayout.LabelField("GPU memory that the terrain stamps use on this computer. More memory makes edits near " +
                "roads and rivers faster. The result is the same.", EditorStyles.wordWrappedMiniLabel);
            EditorGUIUtility.labelWidth = 220f;
            LoogaStampWorld.DistanceFieldBudget = DrawSize(DistanceKey, "Spline Distance Cache",
                "Cached distances to roads, paths and area edges.", LoogaStampWorld.DistanceFieldBudget);
            LoogaStampWorld.WaterFieldBudget = DrawSize(WaterKey, "Water Field Cache",
                "Cached distances to water edges and water heights.", LoogaStampWorld.WaterFieldBudget);
        }

        private static int DrawSize(string key, string label, string tooltip, int value)
        {
            EditorGUI.BeginChangeCheck();
            int size = EditorGUILayout.IntPopup(new GUIContent(label, tooltip), value, SizeLabels, Sizes);
            if (EditorGUI.EndChangeCheck()) EditorPrefs.SetInt(key, size);
            return size;
        }
    }
}
