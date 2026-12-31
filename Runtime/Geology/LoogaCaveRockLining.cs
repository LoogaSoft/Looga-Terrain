using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;

using UnityEngine;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>Settings of the rocks of a cave lining.</summary>
    [Serializable]
    public sealed class CaveRockLining
    {
        [Tooltip("Solid rock prefabs that show all sides.")]
        public List<GameObject> Pieces = new();
        [Tooltip("Smallest and largest scale of the large rocks.")]
        public Vector2 BlockScale = new(0.7f, 1.1f);
        [Tooltip("Smallest and largest scale of the rocks that close the rest.")]
        public Vector2 FillScale = new(0.45f, 0.65f);
        [Tooltip("Largest distance of a rock in front of the cave outline, in meters. The passages get narrower by it. A " +
                 "negative value keeps the rocks behind the outline, free of beams and lamps on the old walls.")]
        [Range(-1f, 2f)] public float Reach = -0.15f;
        [Tooltip("Largest random tilt of a rock, in degrees.")]
        [Range(0f, 45f)] public float Tilt = 8f;
        [Tooltip("Largest random turn of a rock around its upright axis, in degrees.")]
        [Range(0f, 45f)] public float Turn = 14f;
        [Tooltip("Distance in which the same side of a rock does not show again, if other sides fit, in meters.")]
        [Min(0f)] public float RepeatDistance = 18f;
        [Min(1)] public int MaximumRocks = 3000;
        public bool Colliders = true;
        public int Seed = 1;

        internal CaveRockLining Copy()
        {
            var copy = (CaveRockLining)MemberwiseClone();
            copy.Pieces = new List<GameObject>(Pieces);
            return copy;
        }
    }

    /// <summary>
    /// Covers the walls and the roof of a cave with rock prefabs. It covers the passages and chambers of its
    /// <see cref="LoogaCaveSystem"/> that have a Lining Depth. The floors, the openings and the head room stay. The rocks
    /// are not saved with the scene. They build again when the cave shape changes.
    /// </summary>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Looga Terrain/Cave Rock Lining")]
    public sealed class LoogaCaveRockLining : MonoBehaviour, IGeneratedMeshSource, ILiveWork
    {
        [SerializeField] private CaveRockLining _rocks = new();

        private RockKitOutput _output;
#pragma warning disable 0414 // Only the editor reads it.
        [NonSerialized] private bool _queued;
#pragma warning restore 0414
        [NonSerialized] private LoogaCaveSystem _system;
        [NonSerialized] private Hash128 _builtKey;
        // The terrain heights of the rocks. A file of other heights builds again.
        [NonSerialized] private Hash128 _groundHash;

        /// <summary>The rock settings. Call <see cref="QueueBuild"/> after a change of a value.</summary>
        public CaveRockLining Rocks
        {
            get => _rocks;
            set
            {
                _rocks = value;
                QueueBuild();
            }
        }

        /// <summary>Number of placed rocks.</summary>
        public int RockCount => _output?.Count ?? 0;
        /// <summary>Share of the walls and the roof that the rocks cover, from 0 to 1.</summary>
        public float Coverage { get; private set; }

        string ILiveWork.WorkName => LiveWork.CaveLinings;

        #region Built-in
        private void OnEnable()
        {
            _system = GetComponentInParent<LoogaCaveSystem>(true);
            string path = GeneratedMeshCache.PlayerPath(this);
            if (path != null && Load(path, null)) return;
            if (Application.isPlaying)
            {
                Rebuild();
                return;
            }
#if UNITY_EDITOR
            LoogaCaveSystem.ShapeChanged -= OnCaveShapeChanged;
            LoogaCaveSystem.ShapeChanged += OnCaveShapeChanged;
            UnityEditor.EditorApplication.update -= EditorTick;
            UnityEditor.EditorApplication.update += EditorTick;
            TerrainCallbacks.heightmapChanged -= OnHeightmapChanged;
            TerrainCallbacks.heightmapChanged += OnHeightmapChanged;
            LiveWork.Add(this);
            _queued = true;
#endif
        }

        private void OnDisable()
        {
#if UNITY_EDITOR
            LoogaCaveSystem.ShapeChanged -= OnCaveShapeChanged;
            UnityEditor.EditorApplication.update -= EditorTick;
            TerrainCallbacks.heightmapChanged -= OnHeightmapChanged;
            LiveWork.Remove(this);
            if (GeneratedReloadHandover.Unloading && _output != null && !((ILiveWork)this).HasPendingWork)
            {
                GeneratedReloadHandover.StoreCheckedGround(ReloadKey, _groundHash);
            }
            CancelBuild();
            ReleaseGroundRead();
#endif
            Release();
        }

        private void OnValidate()
        {
            _queued = true;
        }
        #endregion

        /// <summary>Builds the rocks again after a change of <see cref="Rocks"/>.</summary>
        public void QueueBuild()
        {
            _queued = true;
        }

        /// <summary>Builds the rocks now. Main thread.</summary>
        [ContextMenu("Rebuild")]
        public void Rebuild()
        {
            _queued = false;
#if UNITY_EDITOR
            CancelBuild();
#endif
            Release();
            if (!isActiveAndEnabled || !_system || _system.ShapeValue == 0) return;
            CaveSpace cave = _system.CopyLinedSpace(out Bounds bounds);
            if (cave.Segments.Length == 0) return;
            using var terrain = new TerrainHeightSampler(Area(bounds));
            terrain.WaitForReads();
            _groundHash = terrain.Hash();
            var placements = new List<CliffWallKitBuilder.Placement>();
            Coverage = CaveRockLiningBuilder.Build(cave.Segments, _system.BumpSize, _rocks.Copy(),
                CliffWallKitPiece.Read(_rocks.Pieces), terrain, placements);
            _output = RockKitOutput.Create(this, placements, _rocks.Colliders, false);
#if UNITY_EDITOR
            if (!Application.isPlaying) Write(CacheKey());
#endif
        }

        private static Rect Area(Bounds bounds)
        {
            return Rect.MinMaxRect(bounds.min.x, bounds.min.z, bounds.max.x, bounds.max.z);
        }

        private void Release()
        {
            _output?.Release();
            _output = null;
        }

        private bool Load(string path, Hash128? key)
        {
            RockKitOutput output = RockKitOutput.Load(this, path, key, _rocks.Pieces, _rocks.Colliders, reader =>
            {
                Coverage = reader.ReadSingle();
                _groundHash = Hash128.Parse(reader.ReadString());
            }, false);
            if (output == null) return false;
            Release();
            _output = output;
            return true;
        }

#if UNITY_EDITOR
        // One build on a worker thread. The old rocks stay until it ends.
        private sealed class LiningBuild
        {
            public TerrainHeightSampler Terrain;
            public Hash128 Key;
            public Hash128 GroundHash;
            public Task<float> Task;
            public readonly List<CliffWallKitBuilder.Placement> Placements = new();
            public readonly CancellationTokenSource Cancel = new();
        }

        // Seconds without a height change before the ground check.
        private const double GroundQuietTime = 2.0;

        [NonSerialized] private LiningBuild _build;
        [NonSerialized] private TerrainHeightSampler _groundRead;
        // Time of the last height change, or -1.
        [NonSerialized] private double _groundChange = -1.0;

        bool ILiveWork.HasPendingWork => !Application.isPlaying && (_queued || _build != null ||
            _groundRead != null || _groundChange >= 0.0);

        private string ReloadKey => "LoogaSoft.Terrain.CaveRockLining." + GetEntityId();

        private Hash128 CacheKey()
        {
            Hash128 hash = RockKitOutput.PrefabHash(_rocks.Pieces);
            hash.Append(_system.ShapeValue.ToString());
            return GeneratedMeshCache.StateKey(this, hash);
        }

        bool IGeneratedMeshSource.GetCacheFile(out string path, out Hash128 key)
        {
            path = null;
            key = default;
            if (!isActiveAndEnabled || !_system || _system.ShapeValue == 0) return false;
            path = GeneratedMeshCache.PathOf(this);
            key = CacheKey();
            return true;
        }

        GeneratedMeshBuild IGeneratedMeshSource.BuildForPlayer()
        {
            Rebuild();
            return GeneratedMeshBuild.Built;
        }

        bool IGeneratedMeshSource.PlayerCanBuild => true;

        private void OnCaveShapeChanged(Bounds bounds)
        {
            _queued = true;
        }

        private void EditorTick()
        {
            // A scene close can destroy the component without OnDisable for every subscription.
            if (!this)
            {
                UnityEditor.EditorApplication.update -= EditorTick;
                return;
            }
            if (Application.isPlaying) return;
            UpdateBuild();
            CheckGround();
            if (!_queued) return;
            if (!_system || _system.ShapeValue == 0)
            {
                _queued = false;
                return;
            }
            Hash128 key = CacheKey();
            if (_output != null && key == _builtKey)
            {
                _queued = false;
                return;
            }
            CancelBuild();
            if (Load(GeneratedMeshCache.PathOf(this), key))
            {
                _builtKey = key;
                _queued = false;
                // The stamps can change the ground after a scene load. A script reload does not change it.
                if (!GeneratedReloadHandover.TakeCheckedGround(this, ReloadKey, _groundHash))
                {
                    _groundChange = UnityEditor.EditorApplication.timeSinceStartup;
                }
                return;
            }
            // The heights are not complete during a scene load.
            if (!TerrainBaseHeights.AreSettled) return;
            _queued = false;
            StartBuild(key);
        }

        private void OnHeightmapChanged(UnityEngine.Terrain terrain, RectInt region, bool synchronized)
        {
            if (_output != null || _build != null) _groundChange = UnityEditor.EditorApplication.timeSinceStartup;
        }

        // Builds again when the terrain heights over the rocks differ.
        private void CheckGround()
        {
            if (_groundRead != null)
            {
                if (!_groundRead.IsReady) return;
                bool same = _groundRead.Hash() == _groundHash;
                ReleaseGroundRead();
                if (same) return;
                _builtKey = default;
                StartBuild(CacheKey());
                return;
            }
            if (_groundChange < 0.0 || _build != null || !TerrainBaseHeights.AreSettled ||
                UnityEditor.EditorApplication.timeSinceStartup - _groundChange < GroundQuietTime) return;
            _groundChange = -1.0;
            if (!_system || _system.CopyLinedSpace(out Bounds bounds).Segments.Length == 0) return;
            _groundRead = new TerrainHeightSampler(Area(bounds));
        }

        private void ReleaseGroundRead()
        {
            _groundRead?.Dispose();
            _groundRead = null;
        }

        private void StartBuild(Hash128 key)
        {
            CancelBuild();
            CaveSpace cave = _system.CopyLinedSpace(out Bounds bounds);
            if (cave.Segments.Length == 0)
            {
                Release();
                Coverage = 0f;
                _builtKey = key;
                return;
            }
            var build = new LiningBuild { Key = key, Terrain = new TerrainHeightSampler(Area(bounds)) };
            build.Terrain.WaitForReads();
            build.GroundHash = build.Terrain.Hash();
            CaveRockLining rocks = _rocks.Copy();
            List<CliffWallKitPiece> pieces = CliffWallKitPiece.Read(rocks.Pieces);
            float bumpSize = _system.BumpSize;
            CancellationToken cancel = build.Cancel.Token;
            build.Task = Task.Run(() => CaveRockLiningBuilder.Build(cave.Segments, bumpSize, rocks, pieces, build.Terrain,
                build.Placements, cancel));
            _build = build;
        }

        private void UpdateBuild()
        {
            if (_build == null || !_build.Task.IsCompleted) return;
            LiningBuild build = _build;
            _build = null;
            build.Terrain.Dispose();
            if (build.Task.IsFaulted)
            {
                Debug.LogException(build.Task.Exception, this);
                return;
            }
            Release();
            Coverage = build.Task.Result;
            _groundHash = build.GroundHash;
            _output = RockKitOutput.Create(this, build.Placements, _rocks.Colliders, false);
            Write(build.Key);
        }

        // The worker reads the terrain copy, so it must stop before the copy is released.
        private void CancelBuild()
        {
            if (_build == null) return;
            _build.Cancel.Cancel();
            try
            {
                _build.Task.Wait();
            }
            catch (AggregateException)
            {
                // The result is not used.
            }
            _build.Terrain.Dispose();
            _build = null;
        }

        private void Write(Hash128 key)
        {
            _builtKey = key;
            float coverage = Coverage;
            string ground = _groundHash.ToString();
            _output.Write(GeneratedMeshCache.PathOf(this), key, _rocks.Pieces, writer =>
            {
                writer.Write(coverage);
                writer.Write(ground);
            });
        }
#else
        bool ILiveWork.HasPendingWork => false;
#endif
    }
}
