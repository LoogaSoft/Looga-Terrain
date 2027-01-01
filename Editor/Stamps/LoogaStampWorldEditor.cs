using LoogaSoft.Inspector.Editor;
using LoogaSoft.Instancing;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// The inspector of a stamp world without Looga Terrain. With Looga Terrain on the same object, the Stamps tab shows the
    /// same controls and the Inspector hides this component.
    /// </summary>
    [CustomEditor(typeof(LoogaStampWorld))]
    internal sealed class LoogaStampWorldEditor : LoogaEditor
    {
        private StampsPanel _panel;

        private void OnEnable()
        {
            var world = (LoogaStampWorld)target;
            _panel = new StampsPanel(world, Repaint);
            _panel.Open();
            UpdateVisibility(world.gameObject);
        }

        private void OnDisable()
        {
            _panel.Close();
        }

        public override void OnInspectorGUI()
        {
            LoogaBanner.DrawFor(target.GetType());
            _panel.Draw();
        }

        /// <summary>
        /// Hides the stamp world and its instance set on an object with Looga Terrain, and shows them on any other object.
        /// </summary>
        internal static void UpdateVisibility(GameObject owner)
        {
            if (!owner) return;

            // Without its stamp world, the set has no other controls than its own.
            bool hide = owner.TryGetComponent(out LoogaStampWorld world) && owner.TryGetComponent(out LoogaTerrain _);
            bool changed = world && SetHidden(world, hide);
            if (owner.TryGetComponent(out InstanceSet set) && (!world || world.PlacementSet == set))
            {
                changed |= SetHidden(set, hide);
            }
            if (!changed) return;

            // An open Inspector reads the flag only when it makes its editors.
            EditorApplication.delayCall += () => ActiveEditorTracker.sharedTracker.ForceRebuild();
        }

        private static bool SetHidden(Component component, bool hide)
        {
            bool hidden = (component.hideFlags & HideFlags.HideInInspector) != 0;
            if (hide == hidden) return false;

            component.hideFlags ^= HideFlags.HideInInspector;
            return true;
        }
    }
}
