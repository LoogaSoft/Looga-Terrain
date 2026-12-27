using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using LoogaSoft.Instancing;
using LoogaSoft.Terrain.Grass;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.SceneManagement;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// A steep, coarse rock wall along a cliff-top spline, for sea cliffs, gorge walls and quarry faces. The face
    /// follows a designed profile that can lean over its foot or have a notch at its foot, with buttresses, rock facets
    /// and rock layers. The spline can be open or closed. The mesh is built in the scene and is not saved with it. The
    /// wall has colliders. The kit style covers the same face with rows of rock prefabs instead (see
    /// <see cref="CliffWallKit"/>).
    /// </summary>
    /// <remarks>
    /// The wall covers the steep terrain next to the spline: it finds the terrain face, then places its profile in
    /// front of it. The terrain face must be at least as steep as the rock face, so carve an overhang site with a
    /// steep face (85 to 90 degrees). The rock layers, joints, roughness, ground blend and resolution use the rock
    /// face settings.
    /// </remarks>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Looga Terrain/Cliff Wall")]
    public sealed class LoogaCliffWall : MonoBehaviour, IGrassGround, IGeneratedMeshSource
#if UNITY_EDITOR
        , ILiveWork
#endif
    {
        private const float PointSpacing = 0.25f;
        // Typical section of the stacked layout along the spline, in meters. Short curves share a section.
        private const float SectionLength = 80f;
        private const int SectionsPerCurve = 64;
        // Time without ground changes before the kit style builds again, in seconds.
        private const double GroundQuietTime = 1.0;

        [Header("Spline")]
        [Tooltip("Spline along the top edge of the cliff. It can be open or closed.")]
        [SerializeField] private SplineContainer _spline;

        [Header("Style")]
        [Tooltip("Procedural builds one rock mesh from the profile. Kit sets rows of rock prefabs against the terrain " +
                 "face. The face search, the excluded ranges and the colliders of the rock face settings apply to " +
                 "both styles.")]
        [SerializeField] private CliffWallStyle _style = CliffWallStyle.Procedural;
        [SerializeField] private CliffWallKit _kit = new();
        [Tooltip("Optional. The kit style builds again when the stamps change the ground of this source near the wall.")]
        [SerializeField] private RockFaceGroundSource _groundSource;
        [Tooltip("Passages through the kit style, for example on a road. The road network sets them.")]
        [SerializeField] private List<RockFaceOpening> _openings = new();

        [Header("Shape")]
        [SerializeField] private CliffWallShape _shape = new();
        [Tooltip("Optional profile values for each knot of the spline. The values blend between knots.")]
        [SerializeField] private List<CliffWallKnot> _knots = new();
        [SerializeField] private RockFaceSettings _settings = new()
        {
            ColumnSpacing = 0.5f, RowSpacing = 0.5f, SearchInward = 6f, SearchOutward = 40f, FaceAngle = 50f,
            MinimumFaceHeight = 3f, ProfileSmoothing = 4f, CapLength = 3f, Clearance = 0.3f, EndFade = 6f,
            MassDepth = 0f, StrataDepth = 1f, HardShare = 0.45f, BlockRelief = 0.5f, RoughnessDepth = 0.2f
        };

        [Header("Surface")]
        [SerializeField] private Material _material;
        [SerializeField] private ShadowCastingMode _shadowCasting = ShadowCastingMode.On;
        [Tooltip("The procedural grass grows on the ground-covered top, with the grass of the land behind the rim.")]
        [SerializeField] private bool _grassOnTop = true;

        [Header("Levels of Detail")]
        [Tooltip("Largest length of one chunk along the wall, in meters. Each chunk culls and changes detail alone.")]
        [SerializeField, Min(4f)] private float _chunkLength = 40f;
        [Tooltip("Screen height of a chunk below which it uses the second and the third level of detail.")]
        [SerializeField] private Vector2 _lodTransitions = new(0.3f, 0.08f);

        // Distance from a cave at which the wall stops, in meters.
        // Cave distances past this reach do not change the wall, in meters.
        private const float CaveReach = 6f;

        // Submesh of the ground-covered top in the generated chunk meshes (RockFaceChunks).
        private const int CoverSubMesh = 1;

        private RockFaceOutput _output;
        private RockKitOutput _kitOutput;
        private readonly List<MeshRenderer> _groundRenderers = new();
        // Not kept over a script reload, so a build queued before the reload does not block new builds.
#pragma warning disable 0414 // Only the editor reads it.
        [System.NonSerialized] private bool _buildQueued;
#pragma warning restore 0414
        // True from a cache load until the next editor update. OnValidate of the load then queues no build.
        [System.NonSerialized] private bool _loadedFromCache;
        // World XZ area that the last build read, for cave shape and ground changes.
        private Rect _buildArea;
        [System.NonSerialized] private RockFaceGroundSource _watchedSource;
        // Time of the last ground change, or negative when no build waits for the ground.
        [System.NonSerialized] private double _groundChange = -1.0;
        // Hash of the ground that the kit stands on.
        [System.NonSerialized] private Hash128 _groundHash;
#if UNITY_EDITOR
        private const double GroundCheckInterval = 0.05;
        private static double _nextGroundCheck;
        // The ground that a check reads.
        [System.NonSerialized] private TerrainHeightSampler _groundRead;
        // The procedural style does not check the ground of its last build, so it builds only on complete heights.
        [System.NonSerialized] private TerrainBaseHeights.LoadWait _loadWait;
#endif

        public SplineContainer Spline => _spline;
        public CliffWallShape Shape => _shape;
        public RockFaceSettings Settings => _settings;
        public List<CliffWallKnot> Knots => _knots;
        public CliffWallStyle Style => _style;
        public CliffWallKit Kit => _kit;
        public IReadOnlyList<RockFaceOpening> Openings => _openings;
        /// <summary>Wall pieces and foot boulders of the last kit build.</summary>
        public int KitPieceCount { get; private set; }
        /// <summary>Share of the terrain face that the last kit build covered, from 0 to 1.</summary>
        public float KitCoverage { get; private set; }
        public int ChunkCount => _output?.ChunkCount ?? 0;
        public Bounds GeneratedBounds => _output?.Bounds ?? default;
        Bounds IGrassGround.GrassGroundBounds => GeneratedBounds;

        #region Built-in
        private void OnEnable()
        {
            // A second OnEnable without OnDisable must not add second handlers, which OnDisable would leave behind.
            UnityEngine.Splines.Spline.Changed -= OnSplineChanged;
            UnityEngine.Splines.Spline.Changed += OnSplineChanged;
            LoogaCaveSystem.ShapeChanged -= OnCaveShapeChanged;
            LoogaCaveSystem.ShapeChanged += OnCaveShapeChanged;
            LoogaGeneratedVirtualGeometry.Changed -= OnVirtualGeometryChanged;
            LoogaGeneratedVirtualGeometry.Changed += OnVirtualGeometryChanged;
            LoogaCaveEntrance.DetailAreasChanged -= OnCaveEntrancesChanged;
            LoogaCaveEntrance.DetailAreasChanged += OnCaveEntrancesChanged;
            TerrainBaseHeights.Changed -= OnBaseHeightsChanged;
            TerrainBaseHeights.Changed += OnBaseHeightsChanged;
            WatchGround(_groundSource);
#if UNITY_EDITOR
            _loadWait = default;
            UnityEditor.EditorApplication.update -= EditorTick;
            UnityEditor.EditorApplication.update += EditorTick;
            LiveWork.Add(this);
#endif
            if (AdoptAfterReload() || LoadPlayerMeshes() || LoadFromCache()) return;
            // The heights are not complete during a scene load, so the editor tick builds.
            if (Application.isEditor && !Application.isPlaying)
            {
                QueueBuild();
                return;
            }
            Rebuild();
        }

        private void OnDisable()
        {
            UnityEngine.Splines.Spline.Changed -= OnSplineChanged;
            LoogaCaveSystem.ShapeChanged -= OnCaveShapeChanged;
            LoogaGeneratedVirtualGeometry.Changed -= OnVirtualGeometryChanged;
            LoogaCaveEntrance.DetailAreasChanged -= OnCaveEntrancesChanged;
            TerrainBaseHeights.Changed -= OnBaseHeightsChanged;
            WatchGround(null);
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= EditorTick;
            LiveWork.Remove(this);
            if (GeneratedReloadHandover.Unloading && _kitOutput != null && !((ILiveWork)this).HasPendingWork)
            {
                GeneratedReloadHandover.StoreCheckedGround(ReloadKey, _groundHash);
            }
            CancelKitBuild();
            ReleaseGroundRead();
#endif
            // A script reload keeps the meshes. The next domain takes them back if the code did not change.
            if (GeneratedReloadHandover.Unloading && StoreForReload()) return;
            Release();
        }

        // A terrain can replace its splat maps, for example in a scene save. The chunks on it then read the new maps.
        private void Update()
        {
            _output?.RefreshDestroyedGround();
        }

        // OnValidate must not create objects, so it only queues the build.
        private void OnValidate()
        {
            if (!GeneratedReloadHandover.KeepsOutputOnLoadFor(this) && !_loadedFromCache) QueueBuild();
        }
        #endregion

        /// <summary>Sets the cliff-top spline and builds again.</summary>
        public void SetSpline(SplineContainer spline)
        {
            _spline = spline;
            QueueBuild();
        }

        /// <summary>Sets the source whose ground changes build the kit style again. Null = no source.</summary>
        public void SetGroundSource(RockFaceGroundSource groundSource)
        {
            _groundSource = groundSource;
            if (isActiveAndEnabled) WatchGround(groundSource);
        }

        /// <summary>
        /// Replaces the openings of the kit style and builds it again. Returns false when they did not change.
        /// </summary>
        public bool SetOpenings(IEnumerable<RockFaceOpening> openings)
        {
            var next = new List<RockFaceOpening>(openings);
            if (next.Count == _openings.Count && next.TrueForAll(opening => _openings.Contains(opening))) return false;
            _openings = next;
            QueueBuild();
            return true;
        }

        /// <summary>Adds the generated renderers of one LOD level to the list: 0 is the most detailed level.</summary>
        public void GetGeneratedRenderers(int level, List<MeshRenderer> result)
        {
            _output?.GetRenderers(level, result);
        }

        /// <summary>True when the center of a kit rock of the wall is in the area.</summary>
        internal bool HasKitRockIn(Bounds area) => _kitOutput != null && _kitOutput.HasRockIn(area);

        /// <summary>
        /// Adds the vertex count and the bounds of the generated meshes of one LOD level, without a read of the virtual
        /// geometry meshes, for checks that see whether the rock changed.
        /// </summary>
        public void GetGeneratedMeshShapes(int level, List<(int VertexCount, Bounds Bounds)> result)
        {
            _output?.GetMeshShapes(level, result);
        }

        /// <summary>The ground-covered top of the finest level of detail, for the procedural grass.</summary>
        void IGrassGround.GetGrassGroundMeshes(List<GrassGroundMesh> result)
        {
            _groundRenderers.Clear();
            GetGeneratedRenderers(0, _groundRenderers);
            foreach (MeshRenderer renderer in _groundRenderers)
            {
                if (!renderer || !renderer.TryGetComponent(out MeshFilter filter)) continue;
                Mesh mesh = filter.sharedMesh;
                if (mesh && mesh.subMeshCount > CoverSubMesh)
                {
                    result.Add(new GrassGroundMesh(mesh, renderer.localToWorldMatrix, CoverSubMesh));
                }
            }
        }

        /// <summary>Builds the wall now, for example after the terrain changed. Main thread.</summary>
        [ContextMenu("Rebuild")]
        public void Rebuild()
        {
            using ProfilerMarker.AutoScope build = LoogaGeologyMarkers.CliffWallBuild.Auto();
            _buildQueued = false;
#if UNITY_EDITOR
            CancelKitBuild();
#endif
            Release();
            if (!isActiveAndEnabled || !_spline || _spline.Spline == null || _spline.Spline.Count < 2) return;
            Vector3[] points;
            CliffWallKnot[] shapes = null;
            int[] sections = null;
            bool stacked = _style == CliffWallStyle.Kit && _kit.Layout == CliffWallKitLayout.Stacked;
            if (stacked)
            {
                points = SampleSections(out sections);
            }
            else
            {
                points = SamplePoints(out shapes);
            }
            if (points.Length < 2) return;

            _buildArea = BuildArea(points);
            using var terrain = new TerrainHeightSampler(_buildArea);
            terrain.WaitForReads();
            if (_style == CliffWallStyle.Kit)
            {
                BuildKit(points, sections, terrain);
                return;
            }
            RockFaceBuilder.Workspace workspace = RockFaceBuilder.RentWorkspace();
#if UNITY_EDITOR
            RockFaceOutput.BeginCacheRecording();
#endif
            try
            {
                // A cave opening cuts the wall, for example a portal in a quarry face.
                var fractureMeshes = new List<Mesh[]>();
                List<RockFaceStrip> strips = CliffWallBuilder.Build(points, shapes, _spline.Spline.Closed,
                    _settings.Copy(), _shape.Copy(), terrain, workspace,
                    point => LoogaCaveSystem.RockDistance(point, CaveReach), fractureMeshes);
                int chunkColumns = Mathf.Max(4, Mathf.RoundToInt(_chunkLength / _settings.ColumnSpacing));
                _output = RockFaceOutput.Create(strips, name, gameObject.layer, _material, _shadowCasting,
                    chunkColumns, _lodTransitions, _ => true);
                foreach (Mesh[] levels in fractureMeshes)
                {
                    _output.AddLevels(levels, _material, _shadowCasting, _settings.Colliders, _lodTransitions);
                }
                if (_grassOnTop) GrassGround.Register(this);
            }
            finally
            {
                RockFaceBuilder.ReturnWorkspace(workspace);
#if UNITY_EDITOR
                // A build on incomplete heights is not stored, and the editor tick builds again.
                bool complete = Application.isPlaying || GroundIsComplete;
                if (!complete) QueueBuild();
                if (_output != null && !Application.isPlaying && complete)
                {
                    _output.EndCacheRecording(GeneratedMeshCache.PathOf(this), GeneratedMeshCache.Key(this, _spline),
                        JsonUtility.ToJson(new CacheState { BuildArea = _buildArea }));
                }
                else
                {
                    RockFaceChunks.EndRecording();
                }
#endif
                // The output of a build without a cache file, for example in a player or with fracture meshes.
                _output?.ApplyVirtualGeometry(null, null);
            }
        }

        [System.Serializable]
        private sealed class CacheState
        {
            public Rect BuildArea;
        }

        // Takes the output of an earlier editor session. Returns false when the wall must build.
        private bool LoadFromCache()
        {
#if UNITY_EDITOR
            if (Application.isPlaying || !_spline || _spline.Spline == null) return false;
            if (_style == CliffWallStyle.Kit) return LoadKit(GeneratedMeshCache.PathOf(this), KitKey());
            return LoadMeshes(GeneratedMeshCache.PathOf(this), GeneratedMeshCache.Key(this, _spline));
#else
            return false;
#endif
        }

        // Takes the meshes that the player build shipped. Returns false in the editor and when the wall must build.
        private bool LoadPlayerMeshes()
        {
            string path = GeneratedMeshCache.PlayerPath(this);
            if (path == null) return false;
            if (_style == CliffWallStyle.Kit) return LoadKit(path, null);
            using ProfilerMarker.AutoScope load = LoogaGeologyMarkers.ShippedMeshLoad.Auto();
            return LoadMeshes(path, null);
        }

        // Takes the meshes of a cache file. Returns false when there is no file, or when a key is given and the file has
        // another key.
        private bool LoadMeshes(string path, Hash128? key)
        {
            _output = RockFaceOutput.LoadCache(path, key, name, gameObject.layer, _material, _shadowCasting,
                _lodTransitions, out string meta);
            if (_output == null) return false;
            _buildArea = JsonUtility.FromJson<CacheState>(meta).BuildArea;
            _buildQueued = false;
            _loadedFromCache = true;
            if (_grassOnTop) GrassGround.Register(this);
            return true;
        }

#if UNITY_EDITOR
        bool IGeneratedMeshSource.GetCacheFile(out string path, out Hash128 key)
        {
            path = null;
            key = default;
            if (!isActiveAndEnabled || !_spline || _spline.Spline == null) return false;
            path = GeneratedMeshCache.PathOf(this);
            if (_style != CliffWallStyle.Kit)
            {
                key = GeneratedMeshCache.Key(this, _spline);
            }
            else if (!GroundDiffers())
            {
                key = KitKey();
            }
            return true;
        }

        // A procedural wall on incomplete heights builds later in the editor.
        GeneratedMeshBuild IGeneratedMeshSource.BuildForPlayer()
        {
            if (_style != CliffWallStyle.Kit && !GroundIsComplete)
            {
                QueueBuild();
                return GeneratedMeshBuild.Later;
            }
            Rebuild();
            return GeneratedMeshBuild.Built;
        }

        bool IGeneratedMeshSource.PlayerCanBuild => true;
#endif

        #region Kit
        // Sets the kit pieces against the terrain face.
        private void BuildKit(Vector3[] points, int[] sections, TerrainHeightSampler terrain)
        {
            CliffWallKit kit = _kit.Copy();
            List<CliffWallKitPiece> pieces = CliffWallKitPiece.Read(kit.Pieces);
            List<CliffWallKitPiece> footPieces = CliffWallKitPiece.Read(kit.FootBoulders);
            var placements = new List<CliffWallKitBuilder.Placement>();
            KitCoverage = CliffWallKitBuilder.Build(points, sections, _spline.Spline.Closed, _settings.Copy(), kit, pieces,
                footPieces, new KitClearance(_openings, LoogaCaveSystem.CopySpaces(_buildArea))
                {
                    RimGround = kit.KeepRimGroundClear ? terrain : null
                }, terrain, placements);
            SetKit(placements);
#if UNITY_EDITOR
            if (Application.isPlaying) return;
            _groundHash = GroundHash(terrain, _buildArea);
            CheckGroundLater(!TerrainBaseHeights.AreSettled);
            WriteKit(KitKey());
#endif
        }

        private void SetKit(List<CliffWallKitBuilder.Placement> placements)
        {
            _kitOutput = RockKitOutput.Create(this, placements, _settings.Colliders, _kit.ChangesGround);
            KitPieceCount = _kitOutput.Count;
        }

        private void ReleaseKit()
        {
            KitPieceCount = 0;
            _kitOutput?.Release();
            _kitOutput = null;
        }

        // Reads the placements of a cache file. Returns false when there is no file with this key.
        private bool LoadKit(string path, Hash128? key)
        {
            _kitOutput = RockKitOutput.Load(this, path, key, KitPrefabs(), _settings.Colliders, reader =>
            {
                KitCoverage = reader.ReadSingle();
                _buildArea = new Rect(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
                _groundHash = Hash128.Parse(reader.ReadString());
            }, _kit.ChangesGround);
            if (_kitOutput == null) return false;
            KitPieceCount = _kitOutput.Count;
            _buildQueued = false;
            _loadedFromCache = true;
#if UNITY_EDITOR
            CheckGroundLater(!GeneratedReloadHandover.TakeCheckedGround(this, ReloadKey, _groundHash));
#endif
            return true;
        }

        private List<GameObject> KitPrefabs()
        {
            var prefabs = new List<GameObject>(_kit.Pieces);
            prefabs.AddRange(_kit.FootBoulders);
            return prefabs;
        }

#if UNITY_EDITOR
        // The key of the current state, with the meshes of the prefabs and without the ground. A load takes the rocks of the
        // last build at once. A check of the ground follows when the stamps are complete.
        private Hash128 KitKey()
        {
            Hash128 hash = RockKitOutput.PrefabHash(KitPrefabs());
            hash.Append(GeneratedMeshCache.StateKey(this, _spline).ToString());
            return hash;
        }

        string ILiveWork.WorkName => _style == CliffWallStyle.Kit ? LiveWork.KitWalls : LiveWork.CliffWalls;

        bool ILiveWork.HasPendingWork => !Application.isPlaying && (_buildQueued || _style == CliffWallStyle.Kit &&
            (_kitBuild != null || _groundRead != null || _groundChange >= 0.0));

        private bool GroundIsComplete => _loadWait.Done && TerrainBaseHeights.AreSettled;

        private void CheckGroundLater(bool check)
        {
            if (check && !Application.isPlaying) _groundChange = Time.realtimeSinceStartupAsDouble;
        }

        // Builds again only when the ground that the build read changed. The raised ground around the rocks is not a part
        // of it, so the rocks and the raised ground cannot change each other without end.
        private void CheckGround()
        {
            if (_kitBuild != null || _buildQueued) return;
            if (_groundRead != null)
            {
                if (!_groundRead.IsReady) return;
                try
                {
                    if (GroundHash(_groundRead, _buildArea) != _groundHash) QueueBuild();
                }
                catch (System.InvalidOperationException)
                {
                    CheckGroundLater(true);
                }
                ReleaseGroundRead();
                return;
            }
            // The real time starts again at a scene load, so it cannot be a static time.
            double now = UnityEditor.EditorApplication.timeSinceStartup;
            if (_groundChange < 0.0 || Time.realtimeSinceStartupAsDouble - _groundChange <= GroundQuietTime ||
                now < _nextGroundCheck) return;
            _nextGroundCheck = now + GroundCheckInterval;
            if (_groundSource && !_groundSource.IsReady || !TerrainBaseHeights.AreSettled) return;
            _groundChange = -1.0;
            _groundRead = new TerrainHeightSampler(_buildArea);
        }

        private void ReleaseGroundRead()
        {
            _groundRead?.Dispose();
            _groundRead = null;
        }

        // True when a waiting check finds other ground. Ground that is not complete gives no answer.
        private bool GroundDiffers()
        {
            if (_groundChange < 0.0 && _groundRead == null || !TerrainBaseHeights.AreSettled) return false;
            using var terrain = new TerrainHeightSampler(_buildArea);
            return GroundHash(terrain, _buildArea) != _groundHash;
        }

        // The terrain heights and the caves that the blocks stand clear of.
        private static Hash128 GroundHash(TerrainHeightSampler terrain, Rect area)
        {
            Hash128 hash = terrain.Hash();
            foreach (CaveSpace cave in LoogaCaveSystem.CopySpaces(area))
            {
                cave.AppendTo(ref hash);
            }
            return hash;
        }

        // One build of the stacked layout on a worker thread. The old blocks stay until it ends.
        private sealed class KitBuild
        {
            public TerrainHeightSampler Terrain;
            public Rect Area;
            public Hash128 Key;
            public Hash128 GroundHash;
            public Task<float> Task;
            public readonly List<CliffWallKitBuilder.Placement> Placements = new();
            public readonly CancellationTokenSource Cancel = new();
        }

        // Builds that run at the same time in all walls.
        private const int MaximumKitBuilds = 3;
        private static int _kitBuilds;
        /// <summary>True while a kit wall builds on a worker thread.</summary>
        internal static bool KitBuildsRunning => _kitBuilds > 0;
        [System.NonSerialized] private KitBuild _kitBuild;

        private void StartKitBuild()
        {
            CancelKitBuild();
            if (_kitBuilds >= MaximumKitBuilds) return;
            if (_kit.Layout != CliffWallKitLayout.Stacked || !_spline || _spline.Spline == null || _spline.Spline.Count < 2)
            {
                Rebuild();
                return;
            }
            _buildQueued = false;
            Vector3[] points = SampleSections(out int[] sections);
            var build = new KitBuild
            {
                Area = BuildArea(points),
                Key = KitKey()
            };
            build.Terrain = new TerrainHeightSampler(build.Area);
            build.GroundHash = GroundHash(build.Terrain, build.Area);
            CheckGroundLater(!TerrainBaseHeights.AreSettled);
            CliffWallKit kit = _kit.Copy();
            RockFaceSettings settings = _settings.Copy();
            bool closed = _spline.Spline.Closed;
            var clearance = new KitClearance(new List<RockFaceOpening>(_openings), LoogaCaveSystem.CopySpaces(build.Area))
            {
                RimGround = kit.KeepRimGroundClear ? build.Terrain : null
            };
            List<CliffWallKitPiece> pieces = CliffWallKitPiece.Read(kit.Pieces);
            List<CliffWallKitPiece> footPieces = CliffWallKitPiece.Read(kit.FootBoulders);
            CancellationToken cancel = build.Cancel.Token;
            build.Task = Task.Run(() => CliffWallKitBuilder.Build(points, sections, closed, settings, kit, pieces, footPieces,
                clearance, build.Terrain, build.Placements, cancel));
            _kitBuild = build;
            _kitBuilds++;
        }

        private void UpdateKitBuild()
        {
            if (_kitBuild == null || !_kitBuild.Task.IsCompleted) return;
            KitBuild build = _kitBuild;
            _kitBuild = null;
            _kitBuilds--;
            build.Terrain.Dispose();
            if (build.Task.IsFaulted)
            {
                Debug.LogException(build.Task.Exception, this);
                return;
            }
            Release();
            KitCoverage = build.Task.Result;
            _buildArea = build.Area;
            _groundHash = build.GroundHash;
            SetKit(build.Placements);
            WriteKit(build.Key);
        }

        // The worker reads the terrain copy, so it must stop before the copy is released.
        private void CancelKitBuild()
        {
            if (_kitBuild == null) return;
            _kitBuild.Cancel.Cancel();
            try
            {
                _kitBuild.Task.Wait();
            }
            catch (System.AggregateException)
            {
                // The result is not used.
            }
            _kitBuild.Terrain.Dispose();
            _kitBuild = null;
            _kitBuilds--;
        }

        private void WriteKit(Hash128 key)
        {
            float coverage = KitCoverage;
            Rect area = _buildArea;
            string ground = _groundHash.ToString();
            _kitOutput.Write(GeneratedMeshCache.PathOf(this), key, KitPrefabs(), writer =>
            {
                writer.Write(coverage);
                writer.Write(area.x);
                writer.Write(area.y);
                writer.Write(area.width);
                writer.Write(area.height);
                writer.Write(ground);
            });
        }
#endif

        // World points about every quarter meter on each curve of the spline, and the section of each point. The points of a
        // curve depend only on that curve.
        private Vector3[] SampleSections(out int[] sections)
        {
            UnityEngine.Splines.Spline spline = _spline.Spline;
            var points = new List<Vector3>();
            var keys = new List<int>();
            Matrix4x4 toWorld = _spline.transform.localToWorldMatrix;
            int curves = spline.Closed ? spline.Count : spline.Count - 1;
            float mean = spline.GetLength() / Mathf.Max(1, curves);
            int group = Mathf.Max(1, Mathf.RoundToInt(SectionLength / Mathf.Max(1f, mean)));
            for (int index = 0; index < curves; index++)
            {
                BezierCurve curve = spline.GetCurve(index);
                float length = spline.GetCurveLength(index);
                int count = Mathf.Max(1, Mathf.CeilToInt(length / PointSpacing));
                int parts = Mathf.Clamp(Mathf.RoundToInt(length / SectionLength), 1, SectionsPerCurve);
                for (int step = 0; step < count; step++)
                {
                    float t = spline.GetCurveInterpolation(index, length * step / count);
                    points.Add(toWorld.MultiplyPoint3x4(CurveUtility.EvaluatePosition(curve, t)));
                    keys.Add(index / group * SectionsPerCurve + parts * step / count);
                }
            }
            if (!spline.Closed && points.Count > 0)
            {
                points.Add(_spline.EvaluatePosition(1f));
                keys.Add(keys[^1]);
            }
            sections = keys.ToArray();
            return points.ToArray();
        }
        #endregion

        private string ReloadKey => "LoogaSoft.Terrain.CliffWall." + GetEntityId();

        // Stores the output for the next domain. Returns false when the wall must build after the reload. The kit style
        // loads its cache file instead.
        private bool StoreForReload()
        {
#if UNITY_EDITOR
            if (_buildQueued || _output == null) return false;
            return _output.StoreForReload(ReloadKey);
#else
            return false;
#endif
        }

        // Takes the output of the last domain after a script reload. Returns false when the wall must build.
        private bool AdoptAfterReload()
        {
#if UNITY_EDITOR
            _output = RockFaceOutput.TakeAfterReload(this, ReloadKey, out _);
            if (_output == null) return false;
            if (_grassOnTop) GrassGround.Register(this);
            return true;
#else
            return false;
#endif
        }

        // The editor update builds a queued wall. A delayed call was not reliable: a wall queued by a cave change did
        // not build again, and kept the rock over a new opening.
        private void QueueBuild()
        {
            _buildQueued = true;
        }

#if UNITY_EDITOR
        private void EditorTick()
        {
            // A scene close can destroy the component without OnDisable for every subscription.
            if (!this)
            {
                UnityEditor.EditorApplication.update -= EditorTick;
                return;
            }
            _loadedFromCache = false;
            // The stamps also write heights that did not change, for example at an editor start.
            if (!Application.isPlaying)
            {
                CheckGround();
                _loadWait.Step();
            }
            UpdateKitBuild();
            if (!_buildQueued || Application.isPlaying) return;
            if (_style == CliffWallStyle.Kit)
            {
                StartKitBuild();
            }
            else if (_loadWait.Done && TerrainBaseHeights.CheckSettled())
            {
                Rebuild();
            }
        }
#endif

        private void OnCaveShapeChanged(Bounds bounds)
        {
            var area = Rect.MinMaxRect(bounds.min.x, bounds.min.z, bounds.max.x, bounds.max.z);
            if (!_buildArea.Overlaps(area)) return;
#if UNITY_EDITOR
            // The caves also start with a scene load. The check builds again only when the shape differs.
            if (_style == CliffWallStyle.Kit)
            {
                CheckGroundLater(true);
                return;
            }
#endif
            QueueBuild();
        }

        private void WatchGround(RockFaceGroundSource source)
        {
            if (!ReferenceEquals(_watchedSource, null)) _watchedSource.HeightsChanged -= OnGroundHeightsChanged;
            _watchedSource = source;
            if (source) source.HeightsChanged += OnGroundHeightsChanged;
        }

        // A source reports its own changes.
        private void OnBaseHeightsChanged(Rect worldRegion)
        {
            if (!_groundSource) OnGroundHeightsChanged(worldRegion);
        }

        // The procedural style builds by hand, so only the kit style builds again.
        private void OnGroundHeightsChanged(Rect worldRegion)
        {
            if (Application.isPlaying || _style != CliffWallStyle.Kit || !_buildArea.Overlaps(worldRegion)) return;
            _groundChange = Time.realtimeSinceStartupAsDouble;
        }

        private void OnSplineChanged(UnityEngine.Splines.Spline spline, int knotIndex, SplineModification modification)
        {
            if (Application.isPlaying || !_spline) return;
            foreach (UnityEngine.Splines.Spline own in _spline.Splines)
            {
                if (own == spline) QueueBuild();
            }
        }

        // World points about every quarter meter, and the profile values at each.
        private Vector3[] SamplePoints(out CliffWallKnot[] shapes)
        {
            UnityEngine.Splines.Spline spline = _spline.Spline;
            bool closed = spline.Closed;
            float length = _spline.CalculateLength();
            int count = Mathf.Max(8, Mathf.CeilToInt(length / PointSpacing)) + (closed ? 0 : 1);
            var points = new Vector3[count];
            shapes = new CliffWallKnot[count];
            int knots = spline.Count;
            var knotT = new float[knots];
            for (int knot = 0; knot < knots; knot++)
            {
                knotT[knot] = spline.ConvertIndexUnit(knot, PathIndexUnit.Knot, PathIndexUnit.Normalized);
            }
            for (int index = 0; index < count; index++)
            {
                float t = closed ? index / (float)count : index / (float)(count - 1);
                points[index] = _spline.EvaluatePosition(t);
                shapes[index] = ShapeAt(t, knotT, closed);
            }
            return points;
        }

        // The profile values between two knots blend smoothly from one knot to the next.
        private CliffWallKnot ShapeAt(float t, float[] knotT, bool closed)
        {
            int knots = knotT.Length;
            if (_knots.Count == 0) return KnotShape(-1);
            int previous = closed ? knots - 1 : 0;
            for (int knot = 0; knot < knots; knot++)
            {
                if (knotT[knot] <= t) previous = knot;
            }
            int next = closed ? (previous + 1) % knots : Mathf.Min(previous + 1, knots - 1);
            float start = knotT[previous];
            float end = next == 0 && closed ? 1f + knotT[0] : knotT[next];
            float position = t - start;
            if (position < 0f) position += 1f;
            float span = end - start;
            if (span < 0f) span += 1f;
            float share = span > 1e-6f ? Mathf.Clamp01(position / span) : 0f;
            share = share * share * (3f - 2f * share);
            CliffWallKnot a = KnotShape(previous);
            CliffWallKnot b = KnotShape(next);
            return new CliffWallKnot
            {
                Override = true,
                Lean = Mathf.Lerp(a.Lean, b.Lean, share),
                Undercut = Mathf.Lerp(a.Undercut, b.Undercut, share),
                Bulge = Mathf.Lerp(a.Bulge, b.Bulge, share)
            };
        }

        private CliffWallKnot KnotShape(int knot)
        {
            if (knot >= 0 && knot < _knots.Count && _knots[knot].Override) return _knots[knot];
            return new CliffWallKnot
            {
                Override = true, Lean = _shape.Lean, Undercut = _shape.Undercut, Bulge = _shape.Bulge
            };
        }

        private Rect BuildArea(Vector3[] points)
        {
            float reach = _settings.SearchInward + _settings.SearchOutward + _settings.CapLength + 10f;
            if (_style == CliffWallStyle.Kit)
            {
                reach = Mathf.Max(reach, _settings.SearchOutward + _kit.FootDistance.y + 10f);
            }
            return PointRect(points, reach);
        }

        private static Rect PointRect(Vector3[] points, float margin)
        {
            Vector2 min = new(float.MaxValue, float.MaxValue);
            Vector2 max = new(float.MinValue, float.MinValue);
            foreach (Vector3 point in points)
            {
                min = Vector2.Min(min, new Vector2(point.x, point.z));
                max = Vector2.Max(max, new Vector2(point.x, point.z));
            }
            return Rect.MinMaxRect(min.x - margin, min.y - margin, max.x + margin, max.y + margin);
        }

        // The virtual geometry lever changed: the rock loads again for the other path.
        // A cave entrance that enabled after this wall loaded: the chunks near it load again.
        private void OnCaveEntrancesChanged(IReadOnlyList<Bounds> areas)
        {
            if (_output != null && _output.MissesEntrances(areas)) OnVirtualGeometryChanged();
        }

        private void OnVirtualGeometryChanged()
        {
            if (_style == CliffWallStyle.Kit) return;

            Release();
            if (LoadPlayerMeshes() || LoadFromCache()) return;
            Rebuild();
        }

        private void Release()
        {
            GrassGround.Unregister(this);
            _output?.Release();
            _output = null;
            ReleaseKit();
        }
    }
}
