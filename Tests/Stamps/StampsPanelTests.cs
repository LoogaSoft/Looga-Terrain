using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Terrain.Stamps.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    /// <summary>Tests the stamp list, the new stamps and the shared inspector of the Stamps tab.</summary>
    public sealed class StampsPanelTests
    {
        private LoogaStampWorld _world;
        private Transform _folder;

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Assert.Ignore("Stamps require compute shaders.");
            }
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            _world = new GameObject("World").AddComponent<LoogaStampWorld>();
            _folder = AddFolder("Stamps", _world.transform);
        }

        [TearDown]
        public void TearDown()
        {
            Selection.activeObject = null;
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
        }

        [Test]
        public void TreeKeepsTheFoldersAndTheOrder()
        {
            AddFolder("Empty", _folder);
            Transform second = AddFolder("Second", _folder);
            Transform first = AddFolder("First", _folder);
            first.SetSiblingIndex(0);
            AddFolder("Clear", second).gameObject.AddComponent<LoogaClearStamp>();
            GameObject both = AddFolder("Hill", first).gameObject;
            both.AddComponent<LoogaHeightStamp>();
            both.AddComponent<LoogaTextureStamp>();
            AddFolder("Path", first).gameObject.AddComponent<LoogaSplinePath>();
            second.gameObject.SetActive(false);

            var tree = new StampTree(_world);

            Assert.That(tree.Root.Object, Is.EqualTo(_folder.gameObject), "The only folder with stamps is the root.");
            Assert.That(tree.Root.Children.Select(node => node.Object.name), Is.EqualTo(new[] { "First", "Second" }));
            Assert.That(tree.Root.Count, Is.EqualTo(3));
            Assert.That(tree.Root.Active, Is.EqualTo(2));
            Assert.That(tree.Root.Children[0].Children.Select(node => node.Kinds),
                Is.EqualTo(new[] { "Height, Texture", "Spline Path" }));
            Assert.That(tree.Find("hill").Single().Object, Is.EqualTo(both));
        }

        [Test]
        public void NewStampIsLastAndChangesOnlyItsPlace([ValueSource(nameof(Kinds))] string kind)
        {
            AddFolder("Old", _folder).gameObject.AddComponent<LoogaHeightStamp>();

            GameObject stamp = StampCreator.Create(kind, StampCreator.FindFolder(_world));

            Assert.That(stamp.transform.parent, Is.EqualTo(_folder));
            Assert.That(stamp.transform.GetSiblingIndex(), Is.EqualTo(_folder.childCount - 1));
            Assert.That(stamp.activeInHierarchy);
            Assert.That(Selection.activeGameObject, Is.EqualTo(stamp));
            Assert.That(new StampTree(_world).Root.Count, Is.EqualTo(2));
            foreach (StampFalloff falloff in FindFalloffs(stamp))
            {
                Assert.That(falloff.Shape, Is.Not.EqualTo(FalloffShape.Global));
            }
        }

        [Test]
        public void MenuAddsAStampToTheSelectedFolderAndUndoRemovesIt()
        {
            Transform folder = AddFolder("Hills", _folder);
            Selection.activeGameObject = folder.gameObject;
            Undo.IncrementCurrentGroup();

            Assert.That(EditorApplication.ExecuteMenuItem("GameObject/Looga/Stamp/Spline Path"));
            Assert.That(folder.GetComponentsInChildren<LoogaSplinePath>().Length, Is.EqualTo(1));

            Undo.PerformUndo();
            Assert.That(folder.childCount, Is.Zero);
        }

        [Test]
        public void MenuPutsAStampBesideAStampAndIntoABiome()
        {
            AddFolder("Terrains", _world.transform);
            Transform hill = StampCreator.Create("Height", AddFolder("Hills", _folder)).transform;
            Assert.That(EditorApplication.ExecuteMenuItem("GameObject/Looga/Stamp/Clear"));
            Assert.That(Selection.activeTransform.parent, Is.EqualTo(hill.parent));

            Transform biome = StampCreator.Create("Biome", _folder).transform;
            Assert.That(EditorApplication.ExecuteMenuItem("GameObject/Looga/Stamp/Clear"));
            Assert.That(Selection.activeTransform.parent, Is.EqualTo(biome));
            Assert.That(Selection.activeTransform.localToWorldMatrix, Is.EqualTo(biome.localToWorldMatrix));

            Selection.activeTransform = _world.transform.Find("Terrains");
            Assert.That(EditorApplication.ExecuteMenuItem("GameObject/Looga/Stamp/Clear"));
            Assert.That(Selection.activeTransform.parent, Is.EqualTo(_folder));
        }

        [Test]
        public void StampWorldIsHiddenOnlyBesideLoogaTerrain()
        {
            LoogaStampWorldEditor.UpdateVisibility(_world.gameObject);
            Assert.That(IsHidden(), Is.False);

            var terrain = _world.gameObject.AddComponent<LoogaTerrain>();
            LoogaStampWorldEditor.UpdateVisibility(_world.gameObject);
            Assert.That(IsHidden());

            Object.DestroyImmediate(terrain);
            LoogaStampWorldEditor.UpdateVisibility(_world.gameObject);
            Assert.That(IsHidden(), Is.False);
        }

        private bool IsHidden()
        {
            return (_world.hideFlags & HideFlags.HideInInspector) != 0;
        }

        private static IEnumerable<string> Kinds()
        {
            return StampCreator.Kinds;
        }

        private static IEnumerable<StampFalloff> FindFalloffs(GameObject stamp)
        {
            foreach (LoogaHeightStamp item in stamp.GetComponentsInChildren<LoogaHeightStamp>()) yield return item.Falloff;
            foreach (LoogaTextureStamp item in stamp.GetComponentsInChildren<LoogaTextureStamp>()) yield return item.Falloff;
            foreach (LoogaDetailStamp item in stamp.GetComponentsInChildren<LoogaDetailStamp>()) yield return item.Falloff;
            foreach (LoogaObjectStamp item in stamp.GetComponentsInChildren<LoogaObjectStamp>()) yield return item.Falloff;
            foreach (LoogaClearStamp item in stamp.GetComponentsInChildren<LoogaClearStamp>()) yield return item.Falloff;
        }

        private static Transform AddFolder(string name, Transform parent)
        {
            Transform folder = new GameObject(name).transform;
            folder.SetParent(parent, false);
            return folder;
        }
    }
}
