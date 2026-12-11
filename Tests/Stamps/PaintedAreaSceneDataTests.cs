using LoogaSoft.Instancing;
using NUnit.Framework;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // The mask of a painted area moves to its scene data asset on save and comes back on load.
    public sealed class PaintedAreaSceneDataTests
    {
        private GameObject _source;
        private GameObject _copy;
        private SceneDataAsset _asset;

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_source);
            Object.DestroyImmediate(_copy);
            Object.DestroyImmediate(_asset);
        }

        [Test]
        public void SavedMaskLeavesTheSerializedAreaAndLoadsBack()
        {
            byte[] mask = Mask(64);
            LoogaPaintedArea area = Area(out _source);
            area.SetMask(mask, 64, true);
            Assert.That(area.SceneDataChanged, Is.True);

            _asset = ScriptableObject.CreateInstance<SceneDataAsset>();
            _asset.SetData(area.WriteSceneData());
            area.OnSceneDataSaved(_asset);
            string json = EditorJsonUtility.ToJson(area);
            Assert.That(json.Length, Is.LessThan(mask.Length / 4), "The saved area must not serialize its mask.");

            LoogaPaintedArea copy = Area(out _copy);
            EditorUtility.CopySerialized(area, copy);
            Assert.That(copy.SceneDataChanged, Is.False);
            Assert.That(copy.WriteSceneData(), Is.EqualTo(mask));
        }

        [Test]
        public void ChangedMaskStaysSerializedUntilTheNextSave()
        {
            LoogaPaintedArea area = Area(out _source);
            area.SetMask(Mask(4), 4, false);
            _asset = ScriptableObject.CreateInstance<SceneDataAsset>();
            _asset.SetData(area.WriteSceneData());
            area.OnSceneDataSaved(_asset);
            byte[] changed = Mask(8);
            area.SetMask(changed, 8, false);

            LoogaPaintedArea copy = Area(out _copy);
            EditorUtility.CopySerialized(area, copy);
            Assert.That(copy.SceneDataChanged, Is.True);
            Assert.That(copy.WriteSceneData(), Is.EqualTo(changed));
        }

        private static LoogaPaintedArea Area(out GameObject gameObject)
        {
            gameObject = new GameObject("Painted area") { hideFlags = HideFlags.HideAndDontSave };
            return gameObject.AddComponent<LoogaPaintedArea>();
        }

        // A 16-bit mask with a distinct value in each sample.
        private static byte[] Mask(int size)
        {
            var data = new byte[size * size * 2];
            for (int i = 0; i < data.Length; i++)
            {
                data[i] = (byte)(i * 37 + 11);
            }
            return data;
        }
    }
}
