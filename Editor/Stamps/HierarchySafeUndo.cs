using System;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Undo for the settings of a component on an object that has a world below it. The normal undo of Unity turns the
    /// object and all objects below it off and on again, and then all terrains, stamps and plants start again. This undo
    /// records a hidden copy of the component, so the objects in the scene stay on.
    /// </summary>
    internal sealed class HierarchySafeUndo : ScriptableObject
    {
        [SerializeField] private Component _target;
        [SerializeField] private Component _copy;
        [SerializeField] private int _version;

        // The version that the component has now. A different recorded version comes from an undo or a redo.
        [NonSerialized] private int _applied;

        private void OnEnable()
        {
            _applied = _version;
            Undo.undoRedoPerformed += OnUndoRedo;
        }

        private void OnDisable()
        {
            Undo.undoRedoPerformed -= OnUndoRedo;
        }

        private void OnDestroy()
        {
            if (_copy) DestroyImmediate(_copy.gameObject);
        }

        /// <summary>Saves the changes of an inspector. Use it in place of ApplyModifiedProperties.</summary>
        public static void Apply(SerializedObject serialized)
        {
            if (!serialized.hasModifiedProperties) return;

            var target = (Component)serialized.targetObject;
            Change(target, "Change " + target.GetType().Name, () => serialized.ApplyModifiedPropertiesWithoutUndo());
        }

        /// <summary>Changes the settings of a component by script, with undo.</summary>
        public static void Change(Component target, string name, Action change)
        {
            HierarchySafeUndo record = Get(target);
            Copy(target, record._copy);
            Undo.RecordObjects(new UnityEngine.Object[] { record, record._copy }, name);
            change();
            Copy(target, record._copy);
            record._version++;
            record._applied = record._version;
            EditorUtility.SetDirty(target);
            PrefabUtility.RecordPrefabInstancePropertyModifications(target);
        }

        private static HierarchySafeUndo Get(Component target)
        {
            HierarchySafeUndo found = null;
            foreach (HierarchySafeUndo record in Resources.FindObjectsOfTypeAll<HierarchySafeUndo>())
            {
                if (record._target == target && record._copy)
                {
                    found = record;
                }
                else if (!record._target)
                {
                    DestroyImmediate(record);
                }
            }
            if (found) return found;

            // The object is inactive before it gets the component, so the copy never runs.
            GameObject owner = EditorUtility.CreateGameObjectWithHideFlags("Undo Copy", HideFlags.HideAndDontSave);
            owner.SetActive(false);
            found = CreateInstance<HierarchySafeUndo>();
            found.hideFlags = HideFlags.HideAndDontSave;
            found._target = target;
            found._copy = owner.AddComponent(target.GetType());
            return found;
        }

        private void OnUndoRedo()
        {
            if (!_target || !_copy || _version == _applied) return;

            _applied = _version;
            Copy(_copy, _target);
            EditorUtility.SetDirty(_target);
        }

        // Copies all settings. Unity calls OnValidate on the component when a value changes.
        private static void Copy(Component from, Component to)
        {
            using var source = new SerializedObject(from);
            using var destination = new SerializedObject(to);
            SerializedProperty property = source.GetIterator();
            bool enter = true;
            while (property.Next(enter))
            {
                enter = false;
                if (IsSetting(property.propertyPath))
                {
                    destination.CopyFromSerializedPropertyIfDifferent(property);
                }
            }
            destination.ApplyModifiedPropertiesWithoutUndo();
        }

        // The other top-level properties connect the component to its object, prefab and script.
        private static bool IsSetting(string path)
        {
            return path is not ("m_ObjectHideFlags" or "m_CorrespondingSourceObject" or "m_PrefabInstance" or
                "m_PrefabAsset" or "m_GameObject" or "m_EditorHideFlags" or "m_Script" or "m_EditorClassIdentifier");
        }
    }
}
