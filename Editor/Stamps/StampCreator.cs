using System;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>
    /// Makes new stamps at the center of the Scene view, from the Stamps tab or the GameObject menu. A new stamp is a
    /// circle of 100 m, so it never changes the whole world.
    /// </summary>
    internal static class StampCreator
    {
        private const string Menu = "GameObject/Looga/Stamp/";
        private const float NewStampSize = 100f;
        private const float NewStampHeight = 20f;

        private static readonly (string Name, Action<GameObject> Build)[] _kinds =
        {
            ("Height", stamp => stamp.AddComponent<LoogaHeightStamp>()),
            ("Texture", stamp => stamp.AddComponent<LoogaTextureStamp>()),
            ("Detail Plants", stamp => stamp.AddComponent<LoogaDetailStamp>()),
            ("Objects", stamp => stamp.AddComponent<LoogaObjectStamp>()),
            ("Clear", stamp => stamp.AddComponent<LoogaClearStamp>()),
            ("Spline Path", BuildSplinePath),
            ("Pads", LoogaPadStampEditor.Build),
            ("Biome", BuildBiome)
        };

        /// <summary>The names of the kinds of stamps, for <see cref="Create"/>.</summary>
        internal static IEnumerable<string> Kinds
        {
            get
            {
                foreach ((string name, _) in _kinds)
                {
                    yield return name;
                }
            }
        }

        /// <summary>Makes a stamp below a folder and selects it. It applies after all other stamps of the folder.</summary>
        internal static GameObject Create(string kind, Transform folder)
        {
            Action<GameObject> build = Array.Find(_kinds, item => item.Name == kind).Build;
            if (build == null) throw new ArgumentException("There is no stamp of the kind '" + kind + "'.", nameof(kind));

            // The stamp starts when it is complete.
            var stamp = new GameObject(GameObjectUtility.GetUniqueNameForSibling(folder, kind));
            stamp.SetActive(false);
            stamp.transform.SetParent(folder, false);
            // A stamp of a biome keeps the place of the biome, because the biome gives the area.
            if (!folder.GetComponentInParent<LoogaBiome>(true))
            {
                stamp.transform.SetPositionAndRotation(StampSceneView.GroundAtCentre(), Quaternion.identity);
                stamp.transform.localScale = new Vector3(NewStampSize, NewStampHeight, NewStampSize);
            }
            build(stamp);
            stamp.SetActive(true);
            Undo.RegisterCreatedObjectUndo(stamp, "Add " + kind + " stamp");
            Selection.activeGameObject = stamp;
            return stamp;
        }

        [MenuItem(Menu + "Height", false, 9)]
        private static void CreateHeight(MenuCommand command) => Create("Height", command);

        [MenuItem(Menu + "Texture", false, 9)]
        private static void CreateTexture(MenuCommand command) => Create("Texture", command);

        [MenuItem(Menu + "Detail Plants", false, 9)]
        private static void CreateDetail(MenuCommand command) => Create("Detail Plants", command);

        [MenuItem(Menu + "Objects", false, 9)]
        private static void CreateObjects(MenuCommand command) => Create("Objects", command);

        [MenuItem(Menu + "Clear", false, 9)]
        private static void CreateClear(MenuCommand command) => Create("Clear", command);

        [MenuItem(Menu + "Spline Path", false, 9)]
        private static void CreateSplinePath(MenuCommand command) => Create("Spline Path", command);

        [MenuItem(Menu + "Pads", false, 9)]
        private static void CreatePads(MenuCommand command) => Create("Pads", command);

        [MenuItem(Menu + "Biome", false, 9)]
        private static void CreateBiome(MenuCommand command) => Create("Biome", command);

        [MenuItem(Menu + "Height", true)]
        [MenuItem(Menu + "Texture", true)]
        [MenuItem(Menu + "Detail Plants", true)]
        [MenuItem(Menu + "Objects", true)]
        [MenuItem(Menu + "Clear", true)]
        [MenuItem(Menu + "Spline Path", true)]
        [MenuItem(Menu + "Pads", true)]
        [MenuItem(Menu + "Biome", true)]
        private static bool HasWorld() => LoogaStampWorld.EnabledWorlds.Count > 0;

        // The stamp goes into the selected folder, or beside the selected stamp. Without one it goes to the stamps of the
        // first world.
        private static void Create(string kind, MenuCommand command)
        {
            // Unity calls the command one time for each selected object.
            if (command.context && command.context != Selection.activeObject) return;

            Transform selected = Selection.activeTransform;
            LoogaStampWorld world = selected ? selected.GetComponentInParent<LoogaStampWorld>(true) : null;
            Transform all = FindFolder(world ? world : LoogaStampWorld.EnabledWorlds[0]);
            Transform folder = selected && selected.IsChildOf(all) ? selected : all;
            while (folder != all && StampTree.HasStamp(folder.gameObject))
            {
                folder = folder.parent;
            }
            Create(kind, folder);
        }

        /// <summary>The folder of new stamps: the child "Stamps" of the world, or the world itself.</summary>
        internal static Transform FindFolder(LoogaStampWorld world)
        {
            Transform folder = world.transform.Find("Stamps");
            return folder ? folder : world.transform;
        }

        // A straight path across the center.
        private static void BuildSplinePath(GameObject stamp)
        {
            stamp.transform.localScale = Vector3.one;
            const float half = 0.5f * NewStampSize;
            var spline = stamp.AddComponent<SplineContainer>();
            spline.Spline = new Spline(new[] { new float3(0f, 0f, -half), new float3(0f, 0f, half) });
            var path = stamp.AddComponent<LoogaSplinePath>();
            path.SetSpline(spline, null, FalloffEasing.Linear);
            path.SetHeight(HeightCombineMode.Override, 4f, 6f, 0f, null, FalloffEasing.Smoothstep);
        }

        // The biome gives its area to the stamps below it, so it starts with one.
        private static void BuildBiome(GameObject stamp)
        {
            stamp.AddComponent<LoogaBiome>().SetGround(false, 1f, Array.Empty<TextureFilterLayer>());
            var objects = new GameObject("Objects");
            objects.transform.SetParent(stamp.transform, false);
            objects.AddComponent<LoogaObjectStamp>();
        }
    }
}
