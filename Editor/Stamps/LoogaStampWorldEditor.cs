using LoogaSoft.Inspector.Editor;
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

        /// <summary>Hides the stamp world of an object with Looga Terrain, and shows it on any other object.</summary>
        internal static void UpdateVisibility(GameObject owner)
        {
            if (!owner || !owner.TryGetComponent(out LoogaStampWorld world)) return;

            bool hide = owner.TryGetComponent(out LoogaTerrain _);
            bool hidden = (world.hideFlags & HideFlags.HideInInspector) != 0;
            if (hide == hidden) return;

            world.hideFlags ^= HideFlags.HideInInspector;
            // An open Inspector reads the flag only when it makes its editors.
            EditorApplication.delayCall += () => ActiveEditorTracker.sharedTracker.ForceRebuild();
        }
    }
}
