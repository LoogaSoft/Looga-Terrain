using System;
using System.Collections.Generic;
using System.Reflection;
using LoogaSoft.Terrain.Instances;
using UnityEditor;
using UnityEditor.Build;
using UnityEditor.Build.Reporting;
using UnityEngine;
using UnityEngine.SceneManagement;
using Object = UnityEngine.Object;

namespace LoogaSoft.Terrain.Editor
{
    /// <summary>
    /// Leaves the overrides of unused sources out of the vegetation settings of a player build. An override keeps its prefab
    /// in the build, with all meshes and textures, also when nothing in the scene places that prefab.
    /// </summary>
    /// <remarks>
    /// The scene of the build gets a copy of the settings asset. The asset does not change. The step runs after the steps
    /// that remove references from the scene, because it must see only the references that ship. Increase the callback
    /// version when the step changes.
    /// </remarks>
    [BuildCallbackVersion(2)]
    internal sealed class VegetationSettingsPlayerBuild : IProcessSceneWithReport
    {
        private readonly struct Holder
        {
            public readonly MonoBehaviour Behaviour;
            public readonly FieldInfo Field;

            public Holder(MonoBehaviour behaviour, FieldInfo field)
            {
                Behaviour = behaviour;
                Field = field;
            }
        }

        private const BindingFlags FieldFlags = BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic |
            BindingFlags.DeclaredOnly;

        public int callbackOrder => 1000;

        public void OnProcessScene(Scene scene, BuildReport report)
        {
            // Play mode in the editor processes scenes without a report.
            if (report == null) return;

            GameObject[] roots = scene.GetRootGameObjects();
            Dictionary<VegetationSettings, List<Holder>> holders = FindHolders(roots);
            if (holders.Count == 0) return;

            // The settings must not count as a user of their own sources.
            foreach (List<Holder> list in holders.Values) SetAll(list, null);
            HashSet<string> used = UsedAssets(roots);
            foreach (KeyValuePair<VegetationSettings, List<Holder>> pair in holders)
            {
                SetAll(pair.Value, WithoutUnused(pair.Key, used, scene.name));
            }
        }

        // The settings, or a copy without the overrides of unused sources.
        private static VegetationSettings WithoutUnused(VegetationSettings settings, HashSet<string> used, string sceneName)
        {
            var unused = new List<string>();
            VegetationSettings copy = Object.Instantiate(settings);
            copy.name = settings.name;
            var serialized = new SerializedObject(copy);
            SerializedProperty overrides = serialized.FindProperty("_overrides");
            for (int index = overrides.arraySize - 1; index >= 0; index--)
            {
                Object source = overrides.GetArrayElementAtIndex(index).FindPropertyRelative("_source").objectReferenceValue;
                if (source && used.Contains(AssetDatabase.GetAssetPath(source))) continue;

                unused.Add(source ? source.name : "missing source");
                overrides.DeleteArrayElementAtIndex(index);
            }
            if (unused.Count == 0)
            {
                Debug.Log("[Looga Terrain] Vegetation settings " + settings.name + " of scene " + sceneName +
                    ": the scene uses the sources of all overrides.");
                Object.DestroyImmediate(copy);
                return settings;
            }
            serialized.ApplyModifiedPropertiesWithoutUndo();
            unused.Sort(StringComparer.Ordinal);
            Debug.Log("[Looga Terrain] Vegetation settings " + settings.name + " of scene " + sceneName + ": " + unused.Count +
                " overrides of sources that the scene does not use left out of the build (" + string.Join(", ", unused) + ").");
            return copy;
        }

        private static HashSet<string> UsedAssets(GameObject[] roots)
        {
            var paths = new HashSet<string>();
            foreach (Object dependency in EditorUtility.CollectDependencies(roots))
            {
                if (!dependency) continue;

                string path = AssetDatabase.GetAssetPath(dependency);
                if (!string.IsNullOrEmpty(path)) paths.Add(path);
            }
            return paths;
        }

        private static Dictionary<VegetationSettings, List<Holder>> FindHolders(GameObject[] roots)
        {
            var holders = new Dictionary<VegetationSettings, List<Holder>>();
            var fields = new Dictionary<Type, List<FieldInfo>>();
            foreach (GameObject root in roots)
            {
                foreach (MonoBehaviour behaviour in root.GetComponentsInChildren<MonoBehaviour>(true))
                {
                    if (!behaviour) continue;

                    foreach (FieldInfo field in SettingsFields(behaviour.GetType(), fields))
                    {
                        var settings = field.GetValue(behaviour) as VegetationSettings;
                        if (!settings) continue;

                        if (!holders.TryGetValue(settings, out List<Holder> list)) holders[settings] = list = new List<Holder>();
                        list.Add(new Holder(behaviour, field));
                    }
                }
            }
            return holders;
        }

        // The serialized fields of a component type that can hold vegetation settings. Reflection finds them in all components,
        // also in those of the project, without a search through the large serialized lists of the scene.
        private static List<FieldInfo> SettingsFields(Type type, Dictionary<Type, List<FieldInfo>> cache)
        {
            if (cache.TryGetValue(type, out List<FieldInfo> fields)) return fields;

            fields = new List<FieldInfo>();
            for (Type current = type; current != null && current != typeof(MonoBehaviour); current = current.BaseType)
            {
                foreach (FieldInfo field in current.GetFields(FieldFlags))
                {
                    bool serialized = field.IsPublic ? !field.IsNotSerialized : field.IsDefined(typeof(SerializeField), false);
                    // A field can have a wider type, for example the quality source of an instance set.
                    bool holds = typeof(Object).IsAssignableFrom(field.FieldType) &&
                        field.FieldType.IsAssignableFrom(typeof(VegetationSettings));
                    if (serialized && holds) fields.Add(field);
                }
            }
            cache[type] = fields;
            return fields;
        }

        private static void SetAll(List<Holder> holders, VegetationSettings settings)
        {
            foreach (Holder holder in holders)
            {
                holder.Field.SetValue(holder.Behaviour, settings);
                EditorUtility.SetDirty(holder.Behaviour);
            }
        }
    }
}
