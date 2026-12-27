using System;
using System.Collections.Generic;
using System.IO;
using LoogaSoft.Instancing;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// The rock prefabs that a kit wall or a kit formation placed. All kit rocks of a scene share one hidden instance set,
    /// so they cull together. The set is not saved with the scene. A cache file keeps the placements and the hash of the
    /// ground that they stand on.
    /// </summary>
    internal sealed class RockKitOutput
    {
        private const int Format = 3;
        private const string RootName = "Rock cliff wall kits";
        // Kit rocks show from far, for example the walls around a map.
        private const float DrawDistance = 6000f;
        private const float ShadowDistance = 3000f;

        private static readonly List<RockKitOutput> Live = new();

        private readonly Component _owner;
        private readonly Dictionary<GameObject, List<InstanceSet.Placement>> _placements;
        private InstanceSet _set;
        // Renderers that do not draw, for the tools that read the rock meshes. Made at the first call.
        private GameObject _tools;

        /// <summary>The outputs that change the ground around their rocks.</summary>
        public static IReadOnlyList<RockKitOutput> Outputs => Live;
        /// <summary>Runs after an output that changes the ground starts or stops to draw.</summary>
        public static event Action OutputsChanged;

        /// <summary>The wall or the formation that made the rocks.</summary>
        public Component Owner => _owner;
        /// <summary>The rocks of each prefab.</summary>
        public IReadOnlyDictionary<GameObject, List<InstanceSet.Placement>> Placements => _placements;
        /// <summary>The number of placed prefabs.</summary>
        public int Count { get; }
        /// <summary>World bounds of the placed prefabs.</summary>
        public Bounds Bounds { get; }

        private RockKitOutput(Component owner, Dictionary<GameObject, List<InstanceSet.Placement>> placements, bool colliders,
            bool changesGround)
        {
            _owner = owner;
            _placements = placements;
            bool first = true;
            Bounds bounds = default;
            foreach (KeyValuePair<GameObject, List<InstanceSet.Placement>> pair in placements)
            {
                if (!_set) _set = FindSet(owner.gameObject.scene, owner.gameObject.layer);
                _set.SetEntry(owner, pair.Key, pair.Value, colliders);
                Count += pair.Value.Count;
                float radius = Radius(pair.Key);
                foreach (InstanceSet.Placement placement in pair.Value)
                {
                    var box = new Bounds(placement.Position, Vector3.one * (2f * radius * placement.Scale.x));
                    if (first) bounds = box;
                    else bounds.Encapsulate(box);
                    first = false;
                }
            }
            Bounds = bounds;
            if (!changesGround) return;
            Live.Add(this);
            OutputsChanged?.Invoke();
        }

        /// <summary>True when the center of a rock is in the area.</summary>
        public bool HasRockIn(Bounds area)
        {
            if (!Bounds.Intersects(area)) return false;
            foreach (List<InstanceSet.Placement> placements in _placements.Values)
            {
                foreach (InstanceSet.Placement placement in placements)
                {
                    if (area.Contains(placement.Position)) return true;
                }
            }
            return false;
        }

        /// <summary>Draws the placements. The result is never null.</summary>
        /// <param name="changesGround">False keeps the ground stamps away from the rocks (<see cref="Outputs"/>).</param>
        public static RockKitOutput Create(Component owner, List<CliffWallKitBuilder.Placement> placements, bool colliders,
            bool changesGround = true)
        {
            var byPrefab = new Dictionary<GameObject, List<InstanceSet.Placement>>();
            foreach (CliffWallKitBuilder.Placement placement in placements)
            {
                if (!byPrefab.TryGetValue(placement.Prefab, out List<InstanceSet.Placement> list))
                {
                    list = new List<InstanceSet.Placement>();
                    byPrefab.Add(placement.Prefab, list);
                }
                list.Add(new InstanceSet.Placement
                {
                    Position = placement.Position,
                    EulerAngles = placement.Rotation.eulerAngles,
                    Scale = Vector3.one * placement.Scale
                });
            }
            return new RockKitOutput(owner, byPrefab, colliders, changesGround);
        }

        /// <summary>Reads a cache file and draws it. Returns null when there is no file with this key.</summary>
        /// <param name="prefabs">Prefabs of the kit. The file holds their places in this list.</param>
        /// <param name="readMeta">Reads the values that the owner wrote.</param>
        public static RockKitOutput Load(Component owner, string path, Hash128? key, IReadOnlyList<GameObject> prefabs,
            bool colliders, Action<BinaryReader> readMeta, bool changesGround = true)
        {
            using BinaryReader reader = GeneratedMeshCache.OpenFile(path, key);
            if (reader == null || reader.ReadInt32() != Format) return null;
            readMeta(reader);
            var placements = new Dictionary<GameObject, List<InstanceSet.Placement>>();
            int entries = reader.ReadInt32();
            for (int entry = 0; entry < entries; entry++)
            {
                int source = reader.ReadInt32();
                int count = reader.ReadInt32();
                GameObject prefab = source >= 0 && source < prefabs.Count ? prefabs[source] : null;
                if (!prefab) return null;
                var list = new List<InstanceSet.Placement>(count);
                for (int placement = 0; placement < count; placement++)
                {
                    list.Add(new InstanceSet.Placement
                    {
                        Position = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                        EulerAngles = new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle()),
                        Scale = Vector3.one * reader.ReadSingle()
                    });
                }
                placements.Add(prefab, list);
            }
            return new RockKitOutput(owner, placements, colliders, changesGround);
        }

#if UNITY_EDITOR
        /// <summary>Writes the placements to a cache file on a worker thread.</summary>
        public void Write(string path, Hash128 key, IReadOnlyList<GameObject> prefabs, Action<BinaryWriter> writeMeta)
        {
            var entries = new List<(int Source, InstanceSet.Placement[] Placements)>();
            foreach (KeyValuePair<GameObject, List<InstanceSet.Placement>> pair in _placements)
            {
                int source = -1;
                for (int index = 0; index < prefabs.Count && source < 0; index++)
                {
                    if (prefabs[index] == pair.Key) source = index;
                }
                entries.Add((source, pair.Value.ToArray()));
            }
            GeneratedMeshCache.WriteFile(path, key, writer =>
            {
                writer.Write(Format);
                writeMeta(writer);
                writer.Write(entries.Count);
                foreach ((int source, InstanceSet.Placement[] list) in entries)
                {
                    writer.Write(source);
                    writer.Write(list.Length);
                    foreach (InstanceSet.Placement placement in list)
                    {
                        writer.Write(placement.Position.x);
                        writer.Write(placement.Position.y);
                        writer.Write(placement.Position.z);
                        writer.Write(placement.EulerAngles.x);
                        writer.Write(placement.EulerAngles.y);
                        writer.Write(placement.EulerAngles.z);
                        writer.Write(placement.Scale.x);
                    }
                }
            });
        }

        /// <summary>The state of the kit prefabs, for a cache key.</summary>
        public static Hash128 PrefabHash(IReadOnlyList<GameObject> prefabs)
        {
            var hash = new Hash128();
            hash.Append(Format);
            foreach (GameObject prefab in prefabs)
            {
                if (prefab) hash.Append(CliffWallKitPiece.Version(prefab).ToString());
            }
            return hash;
        }
#endif

        /// <summary>
        /// Adds renderers that do not draw, with the meshes of one LOD level, for tools that read the rock shape.
        /// </summary>
        public void GetToolRenderers(int level, List<MeshRenderer> result)
        {
            if (!_tools)
            {
                _tools = new GameObject("Rock kit tools " + _owner.name) { hideFlags = HideFlags.HideAndDontSave };
                foreach (KeyValuePair<GameObject, List<InstanceSet.Placement>> pair in _placements)
                {
                    Mesh mesh = LevelMesh(pair.Key, level);
                    if (!mesh) continue;
                    foreach (InstanceSet.Placement placement in pair.Value)
                    {
                        var child = new GameObject("Rock") { hideFlags = HideFlags.HideAndDontSave };
                        child.transform.SetParent(_tools.transform, false);
                        child.transform.SetPositionAndRotation(placement.Position, Quaternion.Euler(placement.EulerAngles));
                        child.transform.localScale = placement.Scale;
                        child.AddComponent<MeshFilter>().sharedMesh = mesh;
                        child.AddComponent<MeshRenderer>().enabled = false;
                    }
                }
            }
            result.AddRange(_tools.GetComponentsInChildren<MeshRenderer>(true));
        }

        /// <summary>A value that changes when a placement changes.</summary>
        public ulong ShapeHash()
        {
            ulong hash = 14695981039346656037UL;
            foreach (KeyValuePair<GameObject, List<InstanceSet.Placement>> pair in _placements)
            {
                foreach (InstanceSet.Placement placement in pair.Value)
                {
                    hash = (hash ^ (uint)placement.Position.GetHashCode()) * 1099511628211UL;
                    hash = (hash ^ (uint)placement.EulerAngles.GetHashCode()) * 1099511628211UL;
                    hash = (hash ^ (uint)placement.Scale.x.GetHashCode()) * 1099511628211UL;
                }
            }
            return hash == 0 ? 1 : hash;
        }

        public void Release()
        {
            Destroy(_tools);
            _tools = null;
            if (Live.Remove(this)) OutputsChanged?.Invoke();
            if (!_set) return;
            _set.RemoveOtherPrototypes(_owner, null);
            if (_set.EntryCount == 0)
            {
                Destroy(_set.gameObject);
            }
            _set = null;
        }

        private static void Destroy(GameObject target)
        {
            if (!target) return;
            if (Application.isPlaying)
            {
                UnityEngine.Object.Destroy(target);
            }
            else
            {
                UnityEngine.Object.DestroyImmediate(target);
            }
        }

        private static InstanceSet FindSet(Scene scene, int layer)
        {
            foreach (InstanceSet existing in Resources.FindObjectsOfTypeAll<InstanceSet>())
            {
                if (existing.gameObject.name == RootName && existing.gameObject.scene == scene &&
                    existing.gameObject.layer == layer) return existing;
            }
            var root = new GameObject(RootName) { hideFlags = HideFlags.HideAndDontSave, layer = layer };
            SceneManager.MoveGameObjectToScene(root, scene);
            var set = root.AddComponent<InstanceSet>();
            set.ConfigureRendering(InstanceWorldContentKind.SceneObject, DrawDistance, ShadowDistance, 0,
                InstanceQualitySettings.Default, InstanceVisibilityMode.Direct);
            return set;
        }

        // Distance from the prefab pivot to the farthest corner of its meshes.
        private static float Radius(GameObject prefab)
        {
            float radius = 0f;
            Matrix4x4 toRoot = prefab.transform.worldToLocalMatrix;
            foreach (MeshFilter filter in prefab.GetComponentsInChildren<MeshFilter>(true))
            {
                if (!filter.sharedMesh) continue;
                Matrix4x4 matrix = toRoot * filter.transform.localToWorldMatrix;
                Bounds bounds = filter.sharedMesh.bounds;
                radius = Mathf.Max(radius, matrix.MultiplyPoint3x4(bounds.center).magnitude +
                                           matrix.MultiplyVector(bounds.extents).magnitude);
            }
            return radius;
        }

        private static Mesh LevelMesh(GameObject prefab, int level)
        {
            if (prefab.TryGetComponent(out LODGroup group) && group.lodCount > 0)
            {
                foreach (Renderer renderer in group.GetLODs()[Mathf.Min(level, group.lodCount - 1)].renderers)
                {
                    if (renderer && renderer.TryGetComponent(out MeshFilter levelFilter)) return levelFilter.sharedMesh;
                }
            }
            MeshFilter filter = prefab.GetComponentInChildren<MeshFilter>(true);
            return filter ? filter.sharedMesh : null;
        }
    }
}
