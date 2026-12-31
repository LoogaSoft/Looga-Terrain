using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LoogaSoft.Instancing;
using LoogaSoft.Terrain.Geology;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Raises the terrain around kit rocks and around the placements of object stamps with a Raise Height, so they stand
    /// in the ground and not on it. Later height stamps, for example pads and roads, still set their own heights.
    /// </summary>
    /// <remarks>
    /// The rocks, the textures and the placements read the heights without this stamp, so the result does not depend on
    /// itself. Place it after the last stamp that reads neighbour heights, for example a smooth stamp. Editor only: the
    /// terrains keep the result.
    /// </remarks>
    [ExecuteAlways]
    [AddComponentMenu("Looga/Stamps/Ground Rise")]
    [DisallowMultipleComponent]
    public sealed class LoogaGroundRise : LoogaNeighbourhoodStamp
#if UNITY_EDITOR
        , ILiveWork
#endif
    {
        private const string ComputeName = "LoogaGroundRise";
        private const float AreaStep = 256f;
        // Seconds without a source change before the build.
        private const double Settle = 1.0;
        // Seconds after which the stamp asks for the placements that it waits for: the normal time, and the time while a stamp
        // still waits for its source texture. The placements would be made again when that texture comes.
        private const double PlacementWait = 0.5;
        private const double SourceWait = 10.0;
        // Most seconds that the first build after a load waits for complete heights.
        private const double FirstWait = 120.0;

        private static readonly int TargetId = Shader.PropertyToID("_Target");
        private static readonly int RiseId = Shader.PropertyToID("_Rise");
        private static readonly int FirstId = Shader.PropertyToID("_First");
        private static readonly int CountId = Shader.PropertyToID("_Count");
        private static readonly int OriginId = Shader.PropertyToID("_Origin");
        private static readonly int TexelSizeId = Shader.PropertyToID("_TexelSize");
        private static readonly int RealHeightId = Shader.PropertyToID("_RealHeight");
        private static readonly int ChunkSizeId = Shader.PropertyToID("_ChunkSize");

        [Header("Kit Rocks")]
#pragma warning disable 0414 // Only the editor reads it.
        [Tooltip("Raise the ground at the rocks of all kit walls and kit formations of the scene.")]
        [SerializeField] private bool _rocks = true;
#pragma warning restore 0414
        [Tooltip("Walls and formations that get no rise.")]
        [SerializeField] private List<MonoBehaviour> _excluded = new();
        [Tooltip("Height of the raised ground at low rock and at tall rock, in metres.")]
        [SerializeField] private Vector2 _rockHeight = new(0.35f, 1.6f);
        [Tooltip("Distance from the rock where the raised ground meets the terrain, at low rock and at tall rock, in metres.")]
        [SerializeField] private Vector2 _rockWidth = new(2f, 7f);
#pragma warning disable 0414 // Only the editor reads them.
        [Tooltip("Height of the rock above the ground at which the tall values apply, in metres.")]
        [SerializeField, Min(1f)] private float _tallRock = 25f;
        [Tooltip("Shape of the slope. 1 = straight. Larger = steeper at the rock and flatter at the end.")]
        [SerializeField, Range(1f, 4f)] private float _profile = 1.8f;
        [Tooltip("Change of the height and the width along the rock.")]
        [SerializeField, Range(0f, 1f)] private float _variation = 0.45f;
        [Tooltip("Typical length of the change, in metres.")]
        [SerializeField, Min(1f)] private float _variationSize = 12f;
#pragma warning restore 0414

        [Header("Placed Objects")]
#pragma warning disable 0414 // Only the editor reads it.
        [Tooltip("Raise the ground around the placements of the object stamps with a Raise Height.")]
        [SerializeField] private bool _objects = true;
#pragma warning restore 0414

        // Area of all chunks of the last build. It tells which terrains have a rise before the first build.
        [SerializeField, HideInInspector] private Rect _area;
        // The chunks that the saved terrain heights contain: x and y = chunk, z = hash of its nodes. After a load or a script
        // reload, only the chunks that differ update the terrain.
        [SerializeField, HideInInspector] private List<Vector3Int> _applied = new();

        /// <summary>The ground rises only here.</summary>
        internal Rect Area => _area;

        /// <summary>The stamp reads no neighbour heights.</summary>
        public override float Reach => 0f;

        internal override bool ReadsNeighbours => false;

        protected override Rect GetArea() => _area;

#if UNITY_EDITOR
        private readonly Dictionary<RockKitOutput, RockGroundMask.Rocks> _footprints = new();
        private readonly Dictionary<Vector2Int, StampMask> _textures = new();
        private GroundRiseMap _map = new();
        private LoogaStampWorld _world;
        private ComputeShader _compute;
        private TerrainHeightSampler _ground;
        private Task<GroundRiseMap.Result> _task;
        private bool _queued;
        private bool _ready;
        // True after the first build of this domain. Until then, a rise of the last domain shows after a script reload.
        private bool _built;
        // Change of the first build, which the stamp reports after it became active.
        private Rect? _lateChange;
        // Area that the stamp world wrote without this stamp, before its first build.
        private Rect? _missed;
        // Area whose heights changed after the rocks in it were read, or that was read while the heights were incomplete.
        private Rect? _changedHeights;
        private double _waitStart;
        // The first build of a loaded stamp starts at this time also on incomplete heights.
        private double _firstDue;
        // The inputs of the rise: the settings, the stamp code, the rocks and the raising placements. The reload state and
        // the chunk file keep it. The first build of a load is not needed when its inputs are the same and no heights
        // changed.
        private string _builtKey;
        // The hash of the raising placements of the last domain. It is valid until something reads the placements.
        private string _keptPlacementHash;
        [NonSerialized] private string _buildKey;
        private double _due;

        public override bool IsReady => _ready;

        /// <summary>Grows with each change of the rise.</summary>
        internal int MapVersion { get; private set; }

        /// <summary>The rise at a world XZ point in metres. Zero before the first build.</summary>
        internal float RiseAt(float x, float z) => _ready ? _map.Sample(x, z) : 0f;

        string ILiveWork.WorkName => LiveWork.GroundRise;

        bool ILiveWork.HasPendingWork => _queued || _task != null || _ground != null || _changedHeights.HasValue ||
            _lateChange.HasValue;

        #region Built-in
        private void OnEnable()
        {
            if (Application.isPlaying) return;
            _world = GetComponentInParent<LoogaStampWorld>(true);
            if (_world)
            {
                // A second OnEnable without OnDisable must not add second handlers, which OnDisable would leave behind.
                _world.PlacementsUpdated -= OnPlacementsUpdated;
                _world.PlacementsUpdated += OnPlacementsUpdated;
                _world.HeightsUpdated -= OnHeightsUpdated;
                _world.HeightsUpdated += OnHeightsUpdated;
            }
            RockKitOutput.OutputsChanged -= Queue;
            RockKitOutput.OutputsChanged += Queue;
            UnityEditor.EditorApplication.update -= Tick;
            UnityEditor.EditorApplication.update += Tick;
            LiveWork.Add(this);
            _firstDue = UnityEditor.EditorApplication.timeSinceStartup + (_applied.Count > 0 ? FirstWait : 0.0);
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved -= OnSceneSaved;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved += OnSceneSaved;
            if (!TakeAfterReload()) Load();
            Queue();
        }

        private void OnDisable()
        {
            if (_world)
            {
                _world.PlacementsUpdated -= OnPlacementsUpdated;
                _world.HeightsUpdated -= OnHeightsUpdated;
            }
            RockKitOutput.OutputsChanged -= Queue;
            UnityEditor.EditorApplication.update -= Tick;
            LiveWork.Remove(this);
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved -= OnSceneSaved;
            Cancel();
            if (GeneratedReloadHandover.Unloading && _ready) StoreForReload();
            foreach (StampMask texture in _textures.Values)
            {
                if (texture) DestroyImmediate(texture);
            }
            _textures.Clear();
            _footprints.Clear();
            _map = new GroundRiseMap();
            _ready = false;
            _built = false;
            _lateChange = null;
            _changedHeights = null;
            _world = null;
        }

        // A settings change builds the chunks again, and only the chunks that differ change the terrain.
        protected override void OnValidate()
        {
            _rockHeight = Vector2.Max(_rockHeight, Vector2.zero);
            _rockWidth = Vector2.Max(_rockWidth, Vector2.one * 0.5f);
            if (isActiveAndEnabled && !Application.isPlaying) Queue();
        }
        #endregion

        #region Load
        private const int FileFormat = 2;

        // The chunk textures survive a script reload, so the terrain writes after it have the rise. The first build compares
        // the chunks with the rocks and the placements, and updates the terrain only where they differ. A scene load reads
        // the chunks from a file in the Library folder.
        [Serializable]
        private sealed class Kept
        {
            public Vector2Int[] Keys;
            public ulong[] Textures;
            // Change that waits for its terrain update. Zero width = none.
            public Rect LateChange;
            public string InputKey;
            public string PlacementHash;
        }

        private string ReloadKey => "LoogaSoft.Terrain.Stamps.GroundRise." + GetEntityId();

        // The textures go to the next domain. OnDisable then does not destroy them.
        private void StoreForReload()
        {
            var keys = new List<Vector2Int>();
            var textures = new List<ulong>();
            foreach (KeyValuePair<Vector2Int, StampMask> pair in _textures)
            {
                keys.Add(pair.Key);
                textures.Add(GeneratedReloadHandover.Id(pair.Value));
            }
            GeneratedReloadHandover.Store(ReloadKey, new Kept
            {
                Keys = keys.ToArray(), Textures = textures.ToArray(), LateChange = _lateChange ?? default,
                InputKey = _builtKey, PlacementHash = PlacementHashForReload()
            });
            _textures.Clear();
        }

        // After a change of the rock or stamp code, only a rise that the terrain has is valid.
        private bool TakeAfterReload()
        {
            if (!GeneratedReloadHandover.TryTake(ReloadKey, out Kept kept) || kept.Keys == null ||
                kept.Textures == null || kept.Keys.Length != kept.Textures.Length) return false;
            bool valid = true;
            var result = new GroundRiseMap.Result();
            for (int index = 0; index < kept.Textures.Length; index++)
            {
                var texture = GeneratedReloadHandover.Find<StampMask>(kept.Textures[index]);
                valid &= texture && texture.Width == GroundRiseMap.Nodes;
                if (!texture) continue;
                _textures[kept.Keys[index]] = texture;
                if (valid) result.Changed[kept.Keys[index]] = texture.Pixels.Reinterpret<float>(1).ToArray();
            }
            // The rise stands on the kit rock of the cliff walls, the formations and the kit faces.
            bool sameCode = GeneratedReloadHandover.CanAdoptForTypes(nameof(LoogaCliffWall),
                nameof(LoogaRockFormation), nameof(LoogaRockKitFace)) && GeneratedReloadHandover.SameStampCode;
            if (!valid || !sameCode && !IsApplied(result.Changed))
            {
                foreach (StampMask texture in _textures.Values) DestroyImmediate(texture);
                _textures.Clear();
                return false;
            }
            _map.Take(result);
            _ready = true;
            _builtKey = kept.InputKey;
            _keptPlacementHash = kept.PlacementHash;
            if (kept.LateChange.width > 0f) _lateChange = kept.LateChange;
            return true;
        }

        // True when these are the chunks that the saved terrain heights contain.
        private bool IsApplied(Dictionary<Vector2Int, float[]> chunks)
        {
            if (chunks.Count == 0 || chunks.Count != _applied.Count) return false;
            foreach (Vector3Int applied in _applied)
            {
                if (!chunks.TryGetValue(new Vector2Int(applied.x, applied.y), out float[] nodes) ||
                    GroundRiseMap.Hash(nodes) != applied.z) return false;
            }
            return true;
        }

        private static Hash128 FileKey => Hash128.Compute("Ground rise " + FileFormat + " " + GroundRiseMap.Nodes);

        private string FilePath => System.IO.Path.ChangeExtension(GeneratedMeshCache.PathOf(this), ".rise");

        private void OnSceneSaved(UnityEngine.SceneManagement.Scene scene)
        {
            if (scene != gameObject.scene || !_ready || ((ILiveWork)this).HasPendingWork) return;
            // A build replaces changed arrays, so the worker reads arrays that do not change.
            var chunks = new List<KeyValuePair<Vector2Int, float[]>>(_map.Chunks);
            string inputs = _builtKey ?? string.Empty;
            GeneratedMeshCache.WriteFile(FilePath, FileKey, writer =>
            {
                var bytes = new byte[GroundRiseMap.Nodes * GroundRiseMap.Nodes * sizeof(float)];
                writer.Write(inputs);
                writer.Write(chunks.Count);
                foreach (KeyValuePair<Vector2Int, float[]> chunk in chunks)
                {
                    writer.Write(chunk.Key.x);
                    writer.Write(chunk.Key.y);
                    Buffer.BlockCopy(chunk.Value, 0, bytes, 0, bytes.Length);
                    writer.Write(bytes);
                }
            });
        }

        // Reads the chunks of the last save when they are the chunks that the saved terrain heights contain.
        private void Load()
        {
            if (_applied.Count == 0) return;
            var result = new GroundRiseMap.Result();
            string inputs;
            try
            {
                using System.IO.BinaryReader reader = GeneratedMeshCache.OpenFile(FilePath, FileKey);
                if (reader == null) return;
                inputs = reader.ReadString();
                int count = reader.ReadInt32();
                if (count != _applied.Count) return;
                int length = GroundRiseMap.Nodes * GroundRiseMap.Nodes * sizeof(float);
                var bytes = new byte[length];
                for (int index = 0; index < count; index++)
                {
                    var key = new Vector2Int(reader.ReadInt32(), reader.ReadInt32());
                    if (!GeneratedMeshCache.ReadAll(reader, bytes, length)) return;
                    var nodes = new float[GroundRiseMap.Nodes * GroundRiseMap.Nodes];
                    Buffer.BlockCopy(bytes, 0, nodes, 0, length);
                    result.Changed[key] = nodes;
                }
            }
            catch (System.IO.IOException)
            {
                // The file only saves time: the first build makes the rise.
                return;
            }
            if (!IsApplied(result.Changed)) return;
            _map.Take(result);
            Upload(result);
            _ready = true;
            _builtKey = inputs.Length > 0 ? inputs : null;
        }
        #endregion

        protected override void Apply(NeighbourhoodTile tile)
        {
            if (!_compute)
            {
                _compute = Resources.Load<ComputeShader>(ComputeName);
                if (!_compute)
                {
                    throw new NotSupportedException("Looga ground rise requires the " + ComputeName + " compute shader.");
                }
            }
            float spacing = tile.TexelSize;
            Vector2 origin = tile.TexelOrigin;
            int size = tile.Target.width;
            var rect = new Rect(origin.x, origin.y, (size - 1) * spacing, (size - 1) * spacing);
            _compute.SetTexture(0, TargetId, tile.Target);
            _compute.SetFloat(TexelSizeId, spacing);
            _compute.SetFloat(RealHeightId, tile.RealHeight);
            _compute.SetFloat(ChunkSizeId, GroundRiseMap.ChunkSize);
            foreach (KeyValuePair<Vector2Int, StampMask> pair in _textures)
            {
                Rect chunk = GroundRiseMap.ChunkRect(pair.Key);
                if (!pair.Value || !chunk.Overlaps(rect)) continue;
                Vector2Int first = Vector2Int.FloorToInt((chunk.min - origin) / spacing) - Vector2Int.one;
                Vector2Int last = Vector2Int.CeilToInt((chunk.max - origin) / spacing) + Vector2Int.one;
                first = Vector2Int.Max(first, Vector2Int.zero);
                last = Vector2Int.Min(last, Vector2Int.one * (size - 1));
                Vector2Int count = last - first + Vector2Int.one;
                if (count.x <= 0 || count.y <= 0) continue;
                _compute.SetTexture(0, RiseId, pair.Value.Texture);
                _compute.SetInts(FirstId, first.x, first.y);
                _compute.SetInts(CountId, count.x, count.y);
                // World XZ of target texel (0, 0) from the chunk corner.
                _compute.SetVector(OriginId, origin - chunk.min);
                _compute.Dispatch(0, Mathf.CeilToInt(count.x / 8f), Mathf.CeilToInt(count.y / 8f), 1);
            }
        }

        #region Build
        private void OnPlacementsUpdated(Rect region)
        {
            if (_objects) Queue();
        }

        // The stamp does not change the heights that it reads, so its own height writes end in the same chunks.
        private void OnHeightsUpdated(Rect region)
        {
            if (!_rocks) return;
            _changedHeights = _changedHeights.HasValue ? Union(_changedHeights.Value, region) : region;
            _due = UnityEditor.EditorApplication.timeSinceStartup + Settle;
        }

        private void Queue()
        {
            _queued = true;
            _due = UnityEditor.EditorApplication.timeSinceStartup + Settle;
        }

        private void Tick()
        {
            // A scene close can destroy the component without OnDisable for every subscription.
            if (!this)
            {
                UnityEditor.EditorApplication.update -= Tick;
                return;
            }
            if (_task != null)
            {
                if (_task.IsCompleted) Finish();
                return;
            }
            if (_ground != null)
            {
                if (_ground.IsReady) StartTask();
                return;
            }
            if (_lateChange.HasValue && UnityEditor.EditorApplication.timeSinceStartup >= _due)
            {
                MarkChanged(_lateChange.Value);
                _lateChange = null;
            }
            if (!_queued && !_changedHeights.HasValue || UnityEditor.EditorApplication.timeSinceStartup < _due ||
                LoogaCliffWall.KitBuildsRunning) return;
            // Kit rock that waits for its build is not in the rock outputs yet, so the rise waits for all kit rock. A rise
            // on part of the rock changed the ground for some seconds, and a quit in that time wrote it to the terrain.
            if (LiveWork.AnyPending(LiveWork.KitRock))
            {
                // The placements do not need the kit rock. The request starts early, so the ground maps, the plants and
                // the checks of the kit rock run at the same time.
                if (!_built && TerrainBaseHeights.AreSettled && HasObjectSources() && !_world.HasStoredPlacements)
                {
                    RequestPlacements();
                }
                _due = UnityEditor.EditorApplication.timeSinceStartup + Settle;
                return;
            }
            // New rocks do not wait for complete heights. The rocks that they change are read again later. A loaded stamp
            // waits, because each build on incomplete heights updates the terrain.
            bool settled = TerrainBaseHeights.AreSettled;
            bool first = !_built && UnityEditor.EditorApplication.timeSinceStartup < _firstDue;
            if (!settled && (!_queued || first))
            {
                _due = UnityEditor.EditorApplication.timeSinceStartup + Settle;
                return;
            }
            _queued = false;
            Begin(settled);
        }

        // Finds the rocks that changed and starts the reads of their ground heights.
        private void Begin(bool settled)
        {
            if (!_built && _ready && settled && !_changedHeights.HasValue && !_lateChange.HasValue && !_missed.HasValue &&
                TryInputKey(out string key) && key == _builtKey)
            {
                // The kept rise has these inputs. The next change reads all rocks again.
                _built = true;
                return;
            }
            var current = new HashSet<RockKitOutput>();
            Rect? read = null;
            Rect? changed = settled ? _changedHeights : null;
            foreach (RockKitOutput output in RockKitOutput.Outputs)
            {
                if (!_rocks || output.Count == 0 || !Uses(output.Owner)) continue;
                current.Add(output);
                Bounds bounds = output.Bounds;
                var rect = Rect.MinMaxRect(bounds.min.x, bounds.min.z, bounds.max.x, bounds.max.z);
                bool has = _footprints.TryGetValue(output, out RockGroundMask.Rocks known);
                if (has && known.Seeds != null && !(changed.HasValue && changed.Value.Overlaps(rect))) continue;
                if (!has)
                {
                    known = RockGroundMask.Copy(output);
                    _footprints[output] = known;
                }
                known.Seeds = null;
                read = read.HasValue ? Union(read.Value, rect) : rect;
            }
            if (settled)
            {
                _changedHeights = null;
            }
            else if (read.HasValue)
            {
                _changedHeights = _changedHeights.HasValue ? Union(_changedHeights.Value, read.Value) : read;
            }
            foreach (RockKitOutput output in new List<RockKitOutput>(_footprints.Keys))
            {
                if (!current.Contains(output)) _footprints.Remove(output);
            }
            // The rocks of a scene load before this stamp builds. A scene without rocks waits for nothing else.
            if (_rocks && current.Count == 0 && !_built && _area.width > 0f && !HasObjectSources()) return;
            if (read.HasValue)
            {
                _ground = new TerrainHeightSampler(read.Value);
                return;
            }
            StartTask();
        }

        private bool Uses(Component owner)
        {
            return owner && owner.gameObject.scene == gameObject.scene &&
                !(owner is MonoBehaviour source && _excluded.Contains(source));
        }

        private bool HasObjectSources()
        {
            if (!_objects || !_world) return false;
            foreach (LoogaObjectStamp stamp in _world.GetComponentsInChildren<LoogaObjectStamp>(false))
            {
                if (stamp.enabled && stamp.RaisesGround) return true;
            }
            return false;
        }

        private void StartTask()
        {
            // The placements of a scene can come after the rocks.
            if (HasObjectSources() && _world.StoredPlacements == null)
            {
                ReleaseGround();
                Queue();
                RequestPlacements();
                return;
            }
            _waitStart = 0.0;
            try
            {
                _ground?.WaitForReads();
            }
            catch (InvalidOperationException)
            {
                // The terrain is in a change. The next update reads it again. The rocks to read have no seeds.
                ReleaseGround();
                Queue();
                return;
            }
            TerrainHeightSampler ground = _ground;
            GroundRiseMap map = _map;
            var rocks = new List<RockGroundMask.Rocks>(_footprints.Values);
            List<GroundRiseMap.Disc> discs = FindDiscs();
            if (!TryInputKey(out _buildKey)) _buildKey = null;
            var band = new GroundRiseMap.RockBand
            {
                Height = _rockHeight, Width = _rockWidth, TallRock = _tallRock, Profile = _profile, Variation = _variation,
                VariationSize = _variationSize
            };
            _task = Task.Run(() => map.Build(rocks, discs, band, ground));
        }

        // Nothing evaluates the placements after a load or a script reload without a saved result, so a small update does it.
        private void RequestPlacements()
        {
            double now = UnityEditor.EditorApplication.timeSinceStartup;
            if (_waitStart <= 0.0) _waitStart = now;
            if (now - _waitStart < PlacementWait || _world.IsUpdating || _world.HasRequestedUpdate ||
                now - _waitStart < SourceWait && _world.SourceTexturesWait) return;
            _waitStart = now;
            _world.RequestUpdate(new Rect(_area.center, Vector2.one));
        }

        /// <summary>Notes a tile whose heights were written without this stamp.</summary>
        internal void NoteMissed(Rect tile)
        {
            if (!_ready) _missed = _missed.HasValue ? Union(_missed.Value, tile) : tile;
        }

        // The key of the current inputs. False while the placements of the raising objects are not there yet.
        private bool TryInputKey(out string key)
        {
            key = null;
            if (HasObjectSources() && !_world.HasStoredPlacements) return false;
            var shapes = new List<ulong>();
            foreach (RockKitOutput output in RockKitOutput.Outputs)
            {
                if (_rocks && output.Count > 0 && Uses(output.Owner)) shapes.Add(output.ShapeHash());
            }
            shapes.Sort();
            var hash = new Hash128();
            hash.Append(GeneratedReloadHandover.StampCodeVersion);
            hash.Append(string.Join(",", _rocks, _objects, _rockHeight.x, _rockHeight.y, _rockWidth.x, _rockWidth.y,
                _tallRock, _profile, _variation, _variationSize));
            foreach (ulong shape in shapes) hash.Append(shape.ToString());
            hash.Append(PlacementHash());
            key = hash.ToString();
            return true;
        }

        // The hash of the raising placements. After a reload that changed no placements, it does not read them again:
        // they are a large file (LoogaStampWorld.StoredPlacements).
        private string PlacementHash()
        {
            if (!string.IsNullOrEmpty(_keptPlacementHash) && _world && _world.ArePlacementsUnread)
            {
                return _keptPlacementHash;
            }
            var hash = new Hash128();
            foreach (GroundRiseMap.Disc disc in FindDiscs())
            {
                hash.Append(string.Join(",", disc.Center.x, disc.Center.y, disc.Radius, disc.Height, disc.Width));
            }
            return hash.ToString();
        }

        // Unread placements must stay unread here: their file already belongs to the next domain.
        private string PlacementHashForReload()
        {
            if (!_world || !_world.HasStoredPlacements) return null;
            return _world.ArePlacementsUnread ? _keptPlacementHash : PlacementHash();
        }

        private List<GroundRiseMap.Disc> FindDiscs()
        {
            var discs = new List<GroundRiseMap.Disc>();
            if (!HasObjectSources() || _world.StoredPlacements == null) return discs;
            foreach (LoogaObjectStamp stamp in _world.GetComponentsInChildren<LoogaObjectStamp>(false))
            {
                if (!stamp.enabled || !stamp.RaisesGround || !_world.StoredPlacements.Contains(stamp)) continue;
                for (int index = 0; index < stamp.Prototypes.Count; index++)
                {
                    // The count first: a read of Prefab loads the prefab.
                    if (!_world.StoredPlacements.Any(stamp, index)) continue;
                    GameObject prefab = stamp.Prototypes[index].Prefab;
                    if (!prefab) continue;
                    Vector2 radii = _world.PrefabRadii(prefab);
                    float radius = Mathf.Lerp(radii.y, radii.x, stamp.RaiseRadius);
                    foreach (StampPlacements.Placement placement in _world.StoredPlacements.Get(stamp, index))
                    {
                        float scale = Mathf.Max(Mathf.Abs(placement.Scale.x), Mathf.Abs(placement.Scale.z));
                        if (scale <= 0f) continue;
                        discs.Add(new GroundRiseMap.Disc
                        {
                            Center = new Vector2(placement.Position.x, placement.Position.z), Radius = radius * scale,
                            Height = stamp.RaiseHeight, Width = stamp.RaiseWidth
                        });
                    }
                }
            }
            return discs;
        }

        private void Finish()
        {
            Task<GroundRiseMap.Result> task = _task;
            _task = null;
            ReleaseGround();
            if (task.IsFaulted)
            {
                Debug.LogException(task.Exception, this);
                return;
            }
            // The sources changed while the worker ran. The next build has all of them.
            if (_queued) return;
            bool first = !_ready;
            int riseBefore = _world ? _world.RiseVersion() : 0;
            _map.Take(task.Result);
            MapVersion++;
            Upload(task.Result);
            bool grown = GrowArea();
            _ready = true;
            _built = true;
            _builtKey = _buildKey;
            Rect? changed = NoteApplied();
            if (_missed.HasValue) changed = changed.HasValue ? Union(changed.Value, _missed.Value) : _missed;
            _missed = null;
            if (_world && task.Result.Region.HasValue) _world.RewritePlacements(task.Result.Region.Value, riseBefore);
            // A new area updates as a whole. The stamp becomes active with its first build.
            if (!changed.HasValue || grown) return;
            if (!first)
            {
                MarkChanged(changed.Value);
                return;
            }
            _lateChange = changed;
            _due = UnityEditor.EditorApplication.timeSinceStartup + Settle;
        }

        // Compares the chunks with those that the terrain has. Returns the area of the chunks that differ.
        private Rect? NoteApplied()
        {
            var old = new Dictionary<Vector2Int, int>();
            foreach (Vector3Int chunk in _applied) old[new Vector2Int(chunk.x, chunk.y)] = chunk.z;
            Rect? changed = null;
            var applied = new List<Vector3Int>();
            foreach (KeyValuePair<Vector2Int, float[]> pair in _map.Chunks)
            {
                int hash = GroundRiseMap.Hash(pair.Value);
                applied.Add(new Vector3Int(pair.Key.x, pair.Key.y, hash));
                if (old.Remove(pair.Key, out int known) && known == hash) continue;
                Rect rect = GroundRiseMap.ChunkRect(pair.Key);
                changed = changed.HasValue ? Union(changed.Value, rect) : rect;
            }
            foreach (Vector2Int removed in old.Keys)
            {
                Rect rect = GroundRiseMap.ChunkRect(removed);
                changed = changed.HasValue ? Union(changed.Value, rect) : rect;
            }
            if (!changed.HasValue) return null;
            applied.Sort((a, b) => a.x != b.x ? a.x.CompareTo(b.x) : a.y.CompareTo(b.y));
            // The list follows the sources, so it does not mark the scene as changed. A scene save stores it.
            _applied = applied;
            return changed;
        }

        private void Upload(GroundRiseMap.Result result)
        {
            foreach (KeyValuePair<Vector2Int, float[]> pair in result.Changed)
            {
                _textures.TryGetValue(pair.Key, out StampMask texture);
                if (pair.Value == null)
                {
                    if (texture) DestroyImmediate(texture);
                    _textures.Remove(pair.Key);
                    continue;
                }
                if (!texture)
                {
                    texture = StampMask.Create("Ground rise (live)", GroundRiseMap.Nodes, GroundRiseMap.Nodes,
                        GraphicsFormat.R32_SFloat, FilterMode.Point);
                    _textures[pair.Key] = texture;
                }
                texture.Pixels.Reinterpret<float>(1).CopyFrom(pair.Value);
                texture.MarkChanged();
            }
        }

        // The area only grows, because each change of it updates the whole stamp.
        private bool GrowArea()
        {
            Rect? need = null;
            foreach (Vector2Int key in _textures.Keys)
            {
                Rect rect = GroundRiseMap.ChunkRect(key);
                need = need.HasValue ? Union(need.Value, rect) : rect;
            }
            if (!need.HasValue) return false;
            Rect area = need.Value;
            bool holds = _area.width > 0f && _area.xMin <= area.xMin && _area.yMin <= area.yMin &&
                _area.xMax >= area.xMax && _area.yMax >= area.yMax;
            if (holds) return false;
            if (_area.width > 0f) area = Union(area, _area);
            _area = Rect.MinMaxRect(Mathf.Floor(area.xMin / AreaStep) * AreaStep, Mathf.Floor(area.yMin / AreaStep) * AreaStep,
                Mathf.Ceil(area.xMax / AreaStep) * AreaStep, Mathf.Ceil(area.yMax / AreaStep) * AreaStep);
            UnityEditor.EditorUtility.SetDirty(this);
            return true;
        }

        // The worker reads the ground copy, so it must stop before the copy is released.
        private void Cancel()
        {
            try
            {
                _task?.Wait();
            }
            catch (AggregateException)
            {
                // The result is not used.
            }
            _task = null;
            ReleaseGround();
        }

        private void ReleaseGround()
        {
            _ground?.Dispose();
            _ground = null;
        }

        private static Rect Union(Rect a, Rect b) => Rect.MinMaxRect(Mathf.Min(a.xMin, b.xMin), Mathf.Min(a.yMin, b.yMin),
            Mathf.Max(a.xMax, b.xMax), Mathf.Max(a.yMax, b.yMax));
        #endregion
#else
        public override bool IsReady => false;

        protected override void Apply(NeighbourhoodTile tile)
        {
        }
#endif
    }
}
