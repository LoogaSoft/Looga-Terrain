using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Leaves the stamp textures out of player builds: the height maps, falloff textures and masks of the height, texture
    /// and placement modifiers, the masks of the area masks, and the prefabs of the object stamps.
    /// </summary>
    /// <remarks>
    /// A player does not update the stamp world, because the terrain data holds the heights, the textures and the
    /// placements. Only a rock generator on a <see cref="LoogaSnapshotGround"/> evaluates stamps, and the player build
    /// ships its meshes or stops (<see cref="LoogaSnapshotGround.ReadableInPlayer"/>). The instance set holds the prefab
    /// of each placement itself. Without this step, the textures use GPU memory in the player (2.2 GB in Kubera World),
    /// and so do the meshes and textures of prefabs without a placement (0.7 GB). The result depends only on the scene, so an incremental
    /// build can keep a scene that it processed before. Increase the callback version when the step changes.
    /// </remarks>
    [BuildCallbackVersion(3)]
    internal sealed class LoogaStampPlayerBuild : IProcessSceneWithReport
    {
        public int callbackOrder => 0;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            // Play mode in the editor processes scenes without a report.
            if (report == null) return;

            int modifiers = 0;
            int textures = 0;
            int prefabs = 0;
            foreach (GameObject root in scene.GetRootGameObjects())
            {
                foreach (MonoBehaviour behaviour in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (!IsModifier(behaviour)) continue;

                    // First, because the search for textures would load the prefabs.
                    if (behaviour is LoogaObjectStamp stamp) prefabs += ClearPrefabs(stamp);
                    int cleared = ClearTextures(behaviour);
                    if (cleared > 0)
                    {
                        modifiers++;
                        textures += cleared;
                    }
                }
            }
            if (textures + prefabs == 0) return;

            Debug.Log("[Looga Terrain] Stamps of scene " + scene.name + ": " + textures + " texture references of " +
                modifiers + " modifiers and " + prefabs + " prefab references of object stamps left out of the build. A player does not update the stamp world.");
        }

        private static bool IsModifier(MonoBehaviour behaviour)
        {
            return behaviour is LoogaHeightModifier || behaviour is LoogaTextureModifier ||
                behaviour is LoogaPlacementModifier || behaviour is LoogaAreaMask;
        }

        // Clears the lazy prefab reference of each prototype. The other settings stay.
        private static int ClearPrefabs(LoogaObjectStamp stamp)
        {
            var serialized = new SerializedObject(stamp);
            SerializedProperty prototypes = serialized.FindProperty("_prototypes");
            int cleared = 0;
            for (int index = 0; index < prototypes.arraySize; index++)
            {
                if (!stamp.Prototypes[index].HasPrefab) continue;

                prototypes.GetArrayElementAtIndex(index).FindPropertyRelative("_prefab").objectReferenceValue = null;
                cleared++;
            }
            if (cleared > 0)
            {
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            return cleared;
        }

        // Clears each texture reference of the serialized fields, also in nested settings such as the falloff.
        private static int ClearTextures(MonoBehaviour behaviour)
        {
            var serialized = new SerializedObject(behaviour);
            SerializedProperty property = serialized.GetIterator();
            int cleared = 0;
            while (property.Next(true))
            {
                if (property.propertyType != SerializedPropertyType.ObjectReference) continue;
                if (property.objectReferenceValue is not Texture) continue;

                property.objectReferenceValue = null;
                cleared++;
            }
            if (cleared > 0)
            {
                serialized.ApplyModifiedPropertiesWithoutUndo();
            }
            return cleared;
        }
    }
}
