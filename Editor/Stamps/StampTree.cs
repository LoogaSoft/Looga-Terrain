using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Editor
{
    /// <summary>The stamps of a world in the folders of the Hierarchy, in apply order.</summary>
    internal sealed class StampTree
    {
        /// <summary>A stamp, or an object that has stamps below it.</summary>
        internal sealed class Node
        {
            public GameObject Object;
            /// <summary>The kinds of the stamps on the object, for example "Height, Texture". Empty for a folder.</summary>
            public string Kinds = string.Empty;
            public readonly List<Node> Children = new();
            /// <summary>Stamp objects here and below.</summary>
            public int Count;
            /// <summary>Stamp objects here and below that apply.</summary>
            public int Active;
        }

        private static readonly List<MonoBehaviour> _components = new();

        /// <summary>The folder that holds all stamps: the world, or the only folder of the world with stamps.</summary>
        internal Node Root { get; }

        internal StampTree(LoogaStampWorld world)
        {
            var stamps = new Dictionary<GameObject, bool>();
            world.GetStampObjects(stamps);
            var nodes = new Dictionary<Transform, Node> { [world.transform] = new() { Object = world.gameObject } };
            foreach (KeyValuePair<GameObject, bool> stamp in stamps)
            {
                Node node = GetNode(stamp.Key.transform, nodes);
                node.Kinds = FindKinds(stamp.Key);
                for (Transform item = stamp.Key.transform; item != world.transform.parent; item = item.parent)
                {
                    nodes[item].Count++;
                    if (stamp.Value) nodes[item].Active++;
                }
            }
            foreach (Node node in nodes.Values)
            {
                node.Children.Sort((a, b) => a.Object.transform.GetSiblingIndex()
                    .CompareTo(b.Object.transform.GetSiblingIndex()));
            }
            Root = nodes[world.transform];
            while (Root.Children.Count == 1 && Root.Children[0].Kinds.Length == 0)
            {
                Root = Root.Children[0];
            }
        }

        /// <summary>Gets the stamps whose name contains the text, in apply order.</summary>
        internal List<Node> Find(string text)
        {
            var found = new List<Node>();
            Find(Root, text, found);
            return found;
        }

        private static void Find(Node node, string text, List<Node> found)
        {
            if (!node.Object) return;

            if (node.Kinds.Length > 0 && node.Object.name.IndexOf(text, StringComparison.OrdinalIgnoreCase) >= 0)
            {
                found.Add(node);
            }
            foreach (Node child in node.Children)
            {
                Find(child, text, found);
            }
        }

        private static Node GetNode(Transform item, Dictionary<Transform, Node> nodes)
        {
            if (nodes.TryGetValue(item, out Node node)) return node;

            node = new Node { Object = item.gameObject };
            nodes[item] = node;
            GetNode(item.parent, nodes).Children.Add(node);
            return node;
        }

        private static string FindKinds(GameObject stamp)
        {
            stamp.GetComponents(_components);
            return string.Join(", ", _components.Where(IsStamp).Select(component => KindOf(component.GetType())).Distinct());
        }

        /// <summary>True for an object with a stamp component.</summary>
        internal static bool HasStamp(GameObject item)
        {
            item.GetComponents(_components);
            return _components.Any(IsStamp);
        }

        private static bool IsStamp(MonoBehaviour component)
        {
            return component is LoogaHeightModifier or LoogaTextureModifier or LoogaPlacementModifier or LoogaPathClear;
        }

        // LoogaHeightStamp gives "Height", LoogaSplinePath gives "Spline Path".
        private static string KindOf(Type type)
        {
            return ObjectNames.NicifyVariableName(type.Name.Replace("Looga", string.Empty).Replace("Stamp", string.Empty));
        }
    }
}
