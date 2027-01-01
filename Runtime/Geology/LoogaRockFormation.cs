using System.Collections.Generic;
using Unity.Profiling;
using UnityEngine;
using UnityEngine.Rendering;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Geology
{
    public enum RockFormationMode
    {
        [Tooltip("Walls around the outline and a crag top over the inside.")]
        Crag,
        [Tooltip("Tall rock blocks with tilted tops and fissures between them. Each block has its own walls and top.")]
        Blocks,
        [Tooltip("A layered mesa or butte. The outline is the top edge, and the faces step down and out through " +
                 "horizontal hard and soft layers to the ground.")]
        Mesa,
        [Tooltip("Stacks of rock prefabs, with the outline, the heights and the block height rules of the block mode.")]
        Kit
    }

    /// <summary>
    /// A rock formation from a closed spline. Crag mode gives walls from below the terrain up to the formation height,
    /// a rounded edge and a crag top. Block mode gives tall rock blocks. Mesa mode gives a layered mesa or butte whose
    /// outline is the top edge. The terrain gives only the ground at the formation, so it needs no raised terrain. The
    /// mesh is built in the scene and is not saved with it. The formation has colliders unless its settings turn them
    /// off.
    /// </summary>
    /// <remarks>
    /// The rock settings share the rock face rules: resolution, strata and joints, roughness, ground blend and the top.
    /// The face detection and envelope search settings of a rock face are not used, except the cap length, which is the
    /// width of the band where the crag top rises over the rounded edge.
    /// </remarks>
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [AddComponentMenu("Looga Terrain/Rock Formation")]
    public sealed class LoogaRockFormation : MonoBehaviour, IGeneratedMeshSource
#if UNITY_EDITOR
        , ILiveWork
#endif
    {
        [Header("Outline")]
        [Tooltip("Closed spline around the foot of the formation.")]
        [SerializeField] private SplineContainer _spline;

        [Header("Height")]
        [Tooltip("Height of the rim above the ground at the outline, in meters.")]
        [SerializeField, Min(2f)] private float _height = 18f;
        [Tooltip("Optional rim height for each knot of the spline, in meters. The height blends between knots. A value " +
                 "of 0 or less uses the formation height.")]
        [SerializeField] private List<float> _knotHeights = new();

        [Header("Ground")]
        [Tooltip("Optional heights that the rock shape stands on, for example a snapshot before the contact stamps that " +
                 "read this rock. Empty = the terrain heights. The ground blend always reads the terrain.")]
        [SerializeField] private RockFaceGroundSource _groundSource;

        [Header("Shape")]
        [Tooltip("Crag = walls and a crag top. Blocks = tall rock blocks with fissures, for limestone pillars. " +
                 "Mesa = layered cliffs and slopes under a caprock, for desert mesas and buttes.")]
        [SerializeField] private RockFormationMode _mode = RockFormationMode.Blocks;
        [SerializeField] private RockFormationShape _shape = new();
        [Tooltip("Shape of the blocks in block mode.")]
        [SerializeField] private RockBlockShape _blocks = new();
        [Tooltip("Layers of the faces in mesa mode.")]
        [SerializeField] private RockMesaShape _mesa = new();
        [Tooltip("Rock prefabs in kit mode.")]
        [SerializeField] private RockFormationKit _kit = new();
        [SerializeField] private RockFaceSettings _settings = new()
        {
            FillTop = true, TopSoil = 0f, ColumnSpacing = 0.5f, RowSpacing = 0.5f
        };

        [Header("Edge")]
        [Tooltip("Raised terrain around the foot of the formation.")]
        [SerializeField] private RockFaceApron _apron = new();

        [Header("Surface")]
        [SerializeField] private Material _material;
        [SerializeField] private ShadowCastingMode _shadowCasting = ShadowCastingMode.On;

        [Header("Levels of Detail")]
        [Tooltip("Largest length of one chunk, in meters. Each chunk culls and changes detail alone.")]
        [SerializeField, Min(4f)] private float _chunkLength = 40f;
        [Tooltip("Screen height of a chunk below which it uses the second and the third level of detail.")]
        [SerializeField] private Vector2 _lodTransitions = new(0.3f, 0.08f);

        private RockFaceOutput _output;
        private RockKitOutput _kitOutput;
        private bool _buildQueued;
        // True from a change of the outline or the settings until the next build.
        private bool _shapeChanged;
        // Hash of the vertex positions and the drawn vertices of the last build. 0 = no build yet.
        [System.NonSerialized] private ulong _shapeHash;
        // True while the rock stands on incomplete ground: terrain heights that can still change in the load, or the
        // terrain because its ground source is not ready.
        [System.NonSerialized] private bool _groundPending;
        // Hash of the ground that the rock stands on.
        [System.NonSerialized] private Hash128 _groundHash;
        // Time of the last change of the ground below the rock, or negative when no check waits.
        [System.NonSerialized] private double _groundChange = -1.0;
        [System.NonSerialized] private RockFaceGroundSource _watchedSource;
#if UNITY_EDITOR
        private const double GroundQuietTime = 0.5;
        private const double GroundReadInterval = 0.05;
        // Metres between the samples of the ground hash.
        private const float GroundHashStep = 1f;
        [System.NonSerialized] private double _nextGroundRead;
        [System.NonSerialized] private TerrainBaseHeights.LoadWait _loadWait;
        // True when the ground below the rock has the ground hash: after a build on complete ground, after a check that
        // found the same ground, or after a load that kept the check. A scene save then writes the ground file.
        [System.NonSerialized] private bool _groundVerified;
        // True from a load until the first ground check, when the ground file of the scene save has the ground hash.
        [System.NonSerialized] private bool _groundFileMatches;
#endif
        // True from a cache load until the next editor update. OnValidate of the load then queues no build.
        [System.NonSerialized] private bool _loadedFromCache;

        /// <summary>
        /// Occurs after a build that follows a change of the outline or the settings. With a ground source it also
        /// occurs after a build whose rock shape changed, because the ground source does not include the stamps that
        /// read the rock. Without a ground source, a build that only reads new terrain heights does not raise it, so a
        /// stamp that reads the rock can rebuild the rock without a loop.
        /// </summary>
        public event System.Action ShapeChanged;

        /// <summary>The heights that the rock shape stands on, or null for the terrain heights.</summary>
        public RockFaceGroundSource GroundSource => _groundSource;

        public SplineContainer Spline => _spline;
        public RockFaceSettings Settings => _settings;
        public RockFormationShape Shape => _shape;
        public RockFormationMode Mode => _mode;
        public RockBlockShape Blocks => _blocks;
        public RockMesaShape Mesa => _mesa;
        public RockFormationKit Kit => _kit;
        /// <summary>Rock prefabs of the last kit build.</summary>
        public int KitPieceCount => _kitOutput?.Count ?? 0;
        public RockFaceApron Apron => _apron;
        public int ChunkCount => _output?.ChunkCount ?? KitPieceCount;
        public Bounds GeneratedBounds => _output?.Bounds ?? _kitOutput?.Bounds ?? default;

        #region Built-in
        private void OnEnable()
        {
            // A second OnEnable without OnDisable must not add second handlers, which OnDisable would leave behind.
            UnityEngine.Splines.Spline.Changed -= OnSplineChanged;
            UnityEngine.Splines.Spline.Changed += OnSplineChanged;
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
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved -= OnSceneSaved;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved += OnSceneSaved;
            LiveWork.Add(this);
#endif
            // OnValidate also runs on a load. That is no change.
            _shapeChanged = false;
            LoadOrBuild();
        }

        private void OnDisable()
        {
            UnityEngine.Splines.Spline.Changed -= OnSplineChanged;
            LoogaGeneratedVirtualGeometry.Changed -= OnVirtualGeometryChanged;
            LoogaCaveEntrance.DetailAreasChanged -= OnCaveEntrancesChanged;
            TerrainBaseHeights.Changed -= OnBaseHeightsChanged;
            WatchGround(null);
#if UNITY_EDITOR
            UnityEditor.EditorApplication.update -= EditorTick;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved -= OnSceneSaved;
            LiveWork.Remove(this);
            if (GeneratedReloadHandover.Unloading && HasRock && !((ILiveWork)this).HasPendingWork)
            {
                GeneratedReloadHandover.StoreCheckedGround(ReloadKey, _groundHash);
            }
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
            _settings.FillTop = true;
            if (GeneratedReloadHandover.KeepsOutputOnLoadFor(this) || _loadedFromCache) return;
            _shapeChanged = true;
            QueueBuild();
        }
        #endregion

        /// <summary>Sets the outline spline and builds again.</summary>
        public void SetSpline(SplineContainer spline)
        {
            _spline = spline;
            _shapeChanged = true;
            QueueBuild();
        }

        /// <summary>
        /// Sets the mode and builds again. The rock of another mode is not kept, but its settings are.
        /// </summary>
        public void SetMode(RockFormationMode mode)
        {
            if (_mode == mode) return;
            _mode = mode;
            _shapeChanged = true;
            QueueBuild();
        }

        /// <summary>
        /// Adds the generated renderers of one LOD level to the list: 0 is the most detailed level. The renderers of the kit
        /// mode do not draw.
        /// </summary>
        public void GetGeneratedRenderers(int level, List<MeshRenderer> result)
        {
            _output?.GetRenderers(level, result);
            _kitOutput?.GetToolRenderers(level, result);
        }

        /// <summary>
        /// Adds the vertex count and the bounds of the generated meshes of one LOD level, without a read of the virtual
        /// geometry meshes, for checks that see whether the rock changed.
        /// </summary>
        public void GetGeneratedMeshShapes(int level, List<(int VertexCount, Bounds Bounds)> result)
        {
            _output?.GetMeshShapes(level, result);
        }

        /// <summary>Builds the formation now. Main thread.</summary>
        [ContextMenu("Rebuild")]
        public void Rebuild()
        {
            using ProfilerMarker.AutoScope build = LoogaGeologyMarkers.RockFormationBuild.Auto();
            ulong previous = _shapeHash;
            Build();
            // The shape on a ground source does not depend on the stamps that read the rock, so a changed shape after a
            // ground change runs those stamps once more and the next build gives the same shape. The stamps also run after
            // the first build, because they can read the rock before it exists.
            bool groundShape = _groundSource && _shapeHash != previous;
            if (!_shapeChanged && !groundShape) return;
            _shapeChanged = false;
            ShapeChanged?.Invoke();
        }

        private void Build()
        {
            _buildQueued = false;
            Release();
            // A direct call can come before the ground is complete. The rock then stands on the ground of this moment. The
            // editor tick builds again, and no build before that is stored.
            _groundPending = !GroundIsComplete;
            if (!isActiveAndEnabled || !_spline || _spline.Spline == null || !_spline.Spline.Closed) return;
            Vector3[] outline = SampleOutline(out float[] heights);
            if (outline.Length < 3) return;

            Rect region = GroundRegion(outline, heights);
            using var terrain = new TerrainHeightSampler(region);
            terrain.WaitForReads();
            using IRockFaceGroundReader shapeGround = OpenGround(region);
            if (_mode == RockFormationMode.Kit)
            {
                BuildKit(outline, heights, region, shapeGround, terrain);
                return;
            }
            RockFaceBuilder.Workspace workspace = RockFaceBuilder.RentWorkspace();
#if UNITY_EDITOR
            RockFaceOutput.BeginCacheRecording();
#endif
            try
            {
                RockFaceSettings settings = _settings.Copy();
                settings.FillTop = true;
                if (_mode == RockFormationMode.Blocks)
                {
                    List<RockFaceStrip> blockStrips = RockBlockBuilder.Build(outline, heights, settings, _shape,
                        _blocks, terrain, workspace, shapeGround);
                    _shapeHash = ShapeHash(blockStrips);
                    _output = RockFaceOutput.CreateGrouped(blockStrips, name, gameObject.layer, _material,
                        _shadowCasting, _chunkLength, _lodTransitions, settings.Colliders);
                    return;
                }
                List<RockFaceStrip> strips = _mode == RockFormationMode.Mesa
                    ? RockMesaBuilder.Build(outline, heights, settings, _shape, _mesa, terrain, workspace, shapeGround)
                    : RockFormationBuilder.Build(outline, heights, settings, _shape, terrain, workspace, shapeGround);
                _shapeHash = ShapeHash(strips);
                int chunkColumns = Mathf.Max(4, Mathf.RoundToInt(_chunkLength / settings.ColumnSpacing));
                _output = RockFaceOutput.Create(strips, name, gameObject.layer, _material, _shadowCasting,
                    chunkColumns, _lodTransitions, _ => settings.Colliders);
            }
            finally
            {
                RockFaceBuilder.ReturnWorkspace(workspace);
                if (_groundSource) ReleaseGroundLater(_groundSource);
#if UNITY_EDITOR
                if (!_groundPending && !Application.isPlaying)
                {
                    _groundHash = GroundHash(region, shapeGround, terrain);
                    _groundVerified = true;
                }
                WriteCache();
#endif
                // The output of a build without a cache file, for example in a player.
                _output?.ApplyVirtualGeometry(null, null);
            }
        }

        private void BuildKit(Vector3[] outline, float[] heights, Rect region, IRockFaceGroundReader shapeGround,
            TerrainHeightSampler terrain)
        {
            IRockFaceGroundReader ground = shapeGround ?? terrain;
            List<CliffWallKitPiece> pieces = CliffWallKitPiece.Read(_kit.Pieces);
            _kitOutput = RockKitOutput.Create(this,
                RockKitFormationBuilder.Build(outline, heights, _kit, _blocks, pieces, ground), _settings.Colliders);
            _shapeHash = _kitOutput.ShapeHash();
            if (_groundSource) ReleaseGroundLater(_groundSource);
#if UNITY_EDITOR
            if (_groundPending || Application.isPlaying) return;
            _groundHash = GroundHash(region, shapeGround, terrain);
            ulong shape = _shapeHash;
            string groundText = _groundHash.ToString();
            _kitOutput.Write(GeneratedMeshCache.PathOf(this), CacheKey(), _kit.Pieces, writer =>
            {
                writer.Write(shape);
                writer.Write(groundText);
            });
            _groundVerified = true;
#endif
        }

#if UNITY_EDITOR
        // The key of the current state without the ground. A load takes the rock of the last build at once. A check of the
        // ground follows when the stamps are complete.
        private Hash128 CacheKey()
        {
            if (_mode != RockFormationMode.Kit) return GeneratedMeshCache.StateKey(this, _spline);
            Hash128 kitKey = RockKitOutput.PrefabHash(_kit.Pieces);
            kitKey.Append(GeneratedMeshCache.StateKey(this, _spline).ToString());
            return kitKey;
        }

        string ILiveWork.WorkName => _mode == RockFormationMode.Kit ? LiveWork.KitFormations : LiveWork.Formations;

        bool ILiveWork.HasPendingWork => !Application.isPlaying && (_buildQueued || _groundPending ||
            _groundChange >= 0.0 && HasRock);

        private void CheckGroundLater(bool check)
        {
            if (check && !Application.isPlaying) _groundChange = Time.realtimeSinceStartupAsDouble;
        }

        // Builds the rock again only when the ground that the build read changed.
        private void CheckGround()
        {
            double now = UnityEditor.EditorApplication.timeSinceStartup;
            if (_groundChange < 0.0 || _groundPending || _buildQueued || !HasRock ||
                Time.realtimeSinceStartupAsDouble - _groundChange <= GroundQuietTime || now < _nextGroundRead ||
                !KitGroundChecks.HasTime()) return;
            if (_groundSource && !_groundSource.IsReady || !TerrainBaseHeights.AreSettled)
            {
                KitGroundChecks.Wait();
                return;
            }
            if (!_spline || _spline.Spline == null || !_spline.Spline.Closed)
            {
                _groundChange = -1.0;
                return;
            }
            if (_groundFileMatches)
            {
                _groundFileMatches = false;
                // The heights are those of the save, and the rock had this ground at the save. The ground check of a
                // ground source evaluates the stamps, which takes seconds after a load.
                if (TerrainBaseHeights.HeightsMatchSave)
                {
                    _groundChange = -1.0;
                    _groundVerified = true;
                    if (_groundSource) ReleaseGroundLater(_groundSource);
                    return;
                }
            }

            Rect region = GroundRegion(SampleOutline(out float[] heights), heights);
            // A prefetch keeps heights (native memory) before the check reads them. The rock face queue keeps the source,
            // so a script reload or the editor exit before the next check still releases them.
            if (_groundSource) LoogaRockFace.KeepGroundUntilIdle(_groundSource);
            if (_groundSource && !_groundSource.Prefetch(region))
            {
                _nextGroundRead = now + GroundReadInterval;
                return;
            }
            _groundChange = -1.0;
            if (GroundDiffers(region))
            {
                QueueBuild();
                return;
            }
            _groundVerified = true;
        }

        private string GroundFilePath => System.IO.Path.ChangeExtension(GeneratedMeshCache.PathOf(this), ".ground");

        private static Hash128 GroundFileKey => Hash128.Compute("Rock formation ground 1");

        // The size and the write time of the scene file, so a ground file belongs to one scene save.
        private static string SceneStamp(string path)
        {
            var info = new System.IO.FileInfo(path);
            return info.Exists ? info.Length + ":" + info.LastWriteTimeUtc.Ticks : string.Empty;
        }

        // Writes the ground of the rock at a scene save, when the rock has the ground of its build.
        private void OnSceneSaved(UnityEngine.SceneManagement.Scene scene)
        {
            if (scene != gameObject.scene || !HasRock || !_groundVerified ||
                _groundChange >= 0.0 || _groundPending || _buildQueued) return;
            string ground = _groundHash.ToString();
            string stamp = SceneStamp(scene.path);
            GeneratedMeshCache.WriteFile(GroundFilePath, GroundFileKey, writer =>
            {
                writer.Write(ground);
                writer.Write(stamp);
            });
        }

        private bool GroundFileMatches()
        {
            try
            {
                using System.IO.BinaryReader reader = GeneratedMeshCache.OpenFile(GroundFilePath, GroundFileKey);
                return reader != null && reader.ReadString() == _groundHash.ToString() &&
                    reader.ReadString() == SceneStamp(gameObject.scene.path);
            }
            catch (System.IO.IOException)
            {
                return false;
            }
        }

        private bool GroundDiffers(Rect region)
        {
            using var terrain = new TerrainHeightSampler(region);
            terrain.WaitForReads();
            using IRockFaceGroundReader shapeGround = OpenGround(region);
            bool differs = GroundHash(region, shapeGround, terrain) != _groundHash;
            if (_groundSource) ReleaseGroundLater(_groundSource);
            return differs;
        }

        // The kit reads only the ground of its shape. The meshes of the other modes also blend into the terrain.
        private Hash128 GroundHash(Rect region, IRockFaceGroundReader shapeGround, TerrainHeightSampler terrain)
        {
            Hash128 hash = shapeGround == null || _mode != RockFormationMode.Kit ? terrain.Hash() : new Hash128();
            if (shapeGround == null) return hash;
            int columns = Mathf.CeilToInt(region.width / GroundHashStep) + 1;
            int rows = Mathf.CeilToInt(region.height / GroundHashStep) + 1;
            var heights = new float[columns * rows];
            for (int row = 0; row < rows; row++)
            {
                for (int column = 0; column < columns; column++)
                {
                    float x = Mathf.Min(region.xMin + column * GroundHashStep, region.xMax);
                    float z = Mathf.Min(region.yMin + row * GroundHashStep, region.yMax);
                    if (!shapeGround.TrySampleHeight(x, z, out float height)) height = float.MinValue;
                    heights[column + row * columns] = height;
                }
            }
            hash.Append(heights);
            return hash;
        }

        // A rock on incomplete ground stays out of the cache.
        private void WriteCache()
        {
            if (_output == null || _groundPending || Application.isPlaying)
            {
                RockFaceChunks.EndRecording();
                return;
            }
            _output.EndCacheRecording(GeneratedMeshCache.PathOf(this), CacheKey(), _shapeHash + " " + _groundHash);
        }
#endif

        // Takes the meshes of an earlier editor session. Returns false when the rock must build.
        private bool LoadFromCache()
        {
#if UNITY_EDITOR
            if (Application.isPlaying || !_spline || _spline.Spline == null) return false;
            return LoadMeshes(GeneratedMeshCache.PathOf(this), CacheKey());
#else
            return false;
#endif
        }

        // Takes the meshes that the player build shipped. Returns false in the editor and when the rock must build.
        private bool LoadPlayerMeshes()
        {
            string path = GeneratedMeshCache.PlayerPath(this);
            if (path == null) return false;
            using ProfilerMarker.AutoScope load = LoogaGeologyMarkers.ShippedMeshLoad.Auto();
            return LoadMeshes(path, null);
        }

        // Takes the meshes of a cache file. Returns false when there is no file, or when a key is given and the file has
        // another key.
        private bool LoadMeshes(string path, Hash128? key)
        {
            if (_mode == RockFormationMode.Kit)
            {
                _kitOutput = RockKitOutput.Load(this, path, key, _kit.Pieces, _settings.Colliders,
                    reader =>
                    {
                        _shapeHash = reader.ReadUInt64();
                        _groundHash = Hash128.Parse(reader.ReadString());
                    });
                if (_kitOutput == null) return false;
            }
            else
            {
                _output = RockFaceOutput.LoadCache(path, key, name, gameObject.layer, _material, _shadowCasting,
                    _lodTransitions, out string meta);
                if (_output == null) return false;
                string[] hashes = meta.Split(' ');
                _shapeHash = ulong.Parse(hashes[0]);
                _groundHash = Hash128.Parse(hashes[1]);
            }
            _buildQueued = false;
            _shapeChanged = false;
            _loadedFromCache = true;
#if UNITY_EDITOR
            CheckLoadedGround();
#endif
            return true;
        }

#if UNITY_EDITOR
        // The last domain can have checked the ground already. Else a check follows when the ground is complete.
        private void CheckLoadedGround()
        {
            bool kept = GeneratedReloadHandover.TakeCheckedGround(this, ReloadKey, _groundHash);
            _groundVerified = kept;
            _groundFileMatches = !kept && GroundFileMatches();
            CheckGroundLater(!kept);
        }

        bool IGeneratedMeshSource.GetCacheFile(out string path, out Hash128 key)
        {
            path = null;
            key = default;
            if (!isActiveAndEnabled || !_spline || _spline.Spline == null) return false;
            path = GeneratedMeshCache.PathOf(this);
            if (_buildQueued) return true;
            // Rock on other ground must build again. Ground that is not complete gives no answer.
            bool check = HasRock && _groundChange >= 0.0 && !_groundPending && (!_groundSource || _groundSource.IsReady) &&
                TerrainBaseHeights.AreSettled && _spline.Spline.Closed;
            if (!check || !GroundDiffers(GroundRegion(SampleOutline(out float[] heights), heights))) key = CacheKey();
            return true;
        }

        // A formation on incomplete ground builds later in the editor. A build now would write no cache file.
        GeneratedMeshBuild IGeneratedMeshSource.BuildForPlayer()
        {
            if (!GroundIsComplete)
            {
                QueueBuild();
                return GeneratedMeshBuild.Later;
            }
            Rebuild();
            return GeneratedMeshBuild.Built;
        }

        bool IGeneratedMeshSource.PlayerCanBuild => !_groundSource || _groundSource.ReadableInPlayer;
#endif

        private bool GroundIsComplete
        {
            get
            {
                if (_groundSource && !_groundSource.IsReady) return false;
#if UNITY_EDITOR
                if (!Application.isPlaying) return _loadWait.Done && TerrainBaseHeights.AreSettled;
#endif
                return true;
            }
        }

        // The heights of the ground source, or null. Without heights from the source, for example while its snapshot
        // waits, or after a failed read, the shape reads the terrain.
        private IRockFaceGroundReader OpenGround(Rect region)
        {
            if (!_groundSource) return null;
            try
            {
                return _groundSource.Open(region);
            }
            catch (System.InvalidOperationException exception)
            {
                Debug.LogWarning(name + ": the ground source has no heights (" + exception.Message +
                                 "). The rock stands on the terrain heights.", this);
                return null;
            }
        }

        // A ground source keeps the heights that it read for the next builds. The formations that wait share them, and they
        // are released after the last one. While rock faces build, the release does not run, because
        // it also releases the heights that their worker threads read. The rock face queue keeps the source, so it
        // releases the heights when it is empty, before a script reload and at the editor exit (a reload can come
        // before the delayed call).
        private static void ReleaseGroundLater(RockFaceGroundSource source)
        {
            LoogaRockFace.KeepGroundUntilIdle(source);
#if UNITY_EDITOR
            if (!Application.isPlaying)
            {
                UnityEditor.EditorApplication.delayCall += () =>
                {
                    if (!LiveWork.AnyPending(LiveWork.AllFormations)) LoogaRockFace.ReleaseGroundIfIdle();
                };
                return;
            }
#endif
            LoogaRockFace.ReleaseGroundIfIdle();
        }

        // FNV-1a hash of the vertex positions and the drawn vertices. The ground blend values are not part of the shape.
        private static ulong ShapeHash(List<RockFaceStrip> strips)
        {
            ulong hash = 14695981039346656037UL;
            foreach (RockFaceStrip strip in strips)
            {
                Vector3[] positions = strip.Positions;
                bool[] active = strip.Active;
                for (int index = 0; index < strip.VertexCount; index++)
                {
                    Vector3 position = positions[index];
                    hash = (hash ^ (uint)position.x.GetHashCode()) * 1099511628211UL;
                    hash = (hash ^ (uint)position.y.GetHashCode()) * 1099511628211UL;
                    hash = (hash ^ (uint)position.z.GetHashCode()) * 1099511628211UL;
                    hash = (hash ^ (active[index] ? 1UL : 0UL)) * 1099511628211UL;
                }
            }
            return hash == 0 ? 1 : hash;
        }

        private string ReloadKey => "LoogaSoft.Terrain.RockFormation." + GetEntityId();

        // Stores the output for the next domain. Returns false when the rock must build after the reload.
        private bool StoreForReload()
        {
#if UNITY_EDITOR
            if (_buildQueued || _groundPending || _output == null) return false;
            return _output.StoreForReload(ReloadKey, _shapeHash, _groundHash);
#else
            return false;
#endif
        }

        // Takes the output of the last domain after a script reload. Returns false when the rock must build.
        private bool AdoptAfterReload()
        {
#if UNITY_EDITOR
            _output = RockFaceOutput.TakeAfterReload(this, ReloadKey, out _shapeHash);
            if (_output == null) return false;
            _groundHash = _output.StoredGround;
            CheckLoadedGround();
            return true;
#else
            return false;
#endif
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
            if (Application.isPlaying) return;
            _loadWait.Step();
            CheckGround();
            // The formations build one after the other, so many changed formations do not stop the editor.
            if ((_buildQueued || _groundPending) && _loadWait.Done && TerrainBaseHeights.CheckSettled() &&
                GroundIsComplete && KitGroundChecks.HasTime()) Rebuild();
        }
#endif

        private void WatchGround(RockFaceGroundSource source)
        {
            if (!ReferenceEquals(_watchedSource, null)) _watchedSource.HeightsChanged -= OnGroundHeightsChanged;
            _watchedSource = source;
            if (source) source.HeightsChanged += OnGroundHeightsChanged;
        }

        // A source reports its own changes. A kit on a source does not read the terrain.
        private void OnBaseHeightsChanged(Rect worldRegion)
        {
            if (!_groundSource || _mode != RockFormationMode.Kit) OnGroundHeightsChanged(worldRegion);
        }

        private void OnGroundHeightsChanged(Rect worldRegion)
        {
            if (Application.isPlaying || !HasRock) return;
            Bounds bounds = GeneratedBounds;
            var area = Rect.MinMaxRect(bounds.min.x, bounds.min.z, bounds.max.x, bounds.max.z);
            if (!area.Overlaps(worldRegion)) return;
            _groundChange = Time.realtimeSinceStartupAsDouble;
#if UNITY_EDITOR
            _groundVerified = false;
            _groundFileMatches = false;
#endif
        }

        private bool HasRock => _output != null || _kitOutput != null;

        // The editor tick builds.
        private void QueueBuild()
        {
            _buildQueued = true;
        }

        private void LoadOrBuild()
        {
            if (AdoptAfterReload() || LoadPlayerMeshes() || LoadFromCache()) return;
            // The heights are not complete during a scene load, so the editor tick builds.
            if (Application.isEditor && !Application.isPlaying)
            {
                QueueBuild();
                return;
            }
            Rebuild();
        }

        private void OnSplineChanged(UnityEngine.Splines.Spline spline, int knotIndex, SplineModification modification)
        {
            if (Application.isPlaying || !_spline) return;
            foreach (UnityEngine.Splines.Spline own in _spline.Splines)
            {
                if (own != spline) continue;
                _shapeChanged = true;
                QueueBuild();
            }
        }

        // World points about every half meter, and the rim height at each.
        private Vector3[] SampleOutline(out float[] heights)
        {
            UnityEngine.Splines.Spline spline = _spline.Spline;
            float length = _spline.CalculateLength();
            int count = Mathf.Max(32, Mathf.CeilToInt(length / 0.5f));
            var points = new Vector3[count];
            heights = new float[count];
            int knots = spline.Count;
            var knotT = new float[knots];
            for (int knot = 0; knot < knots; knot++)
            {
                knotT[knot] = spline.ConvertIndexUnit(knot, PathIndexUnit.Knot, PathIndexUnit.Normalized);
            }
            for (int index = 0; index < count; index++)
            {
                float t = index / (float)count;
                points[index] = _spline.EvaluatePosition(t);
                heights[index] = HeightAt(t, knotT);
            }
            return points;
        }

        // The rim height between two knots blends smoothly from one knot height to the next.
        private float HeightAt(float t, float[] knotT)
        {
            int knots = knotT.Length;
            if (_knotHeights.Count == 0 || knots == 0) return _height;
            int previous = knots - 1;
            for (int knot = 0; knot < knots; knot++)
            {
                if (knotT[knot] <= t) previous = knot;
            }
            int next = (previous + 1) % knots;
            float start = knotT[previous];
            float end = next == 0 ? 1f + knotT[0] : knotT[next];
            float span = end - start;
            if (span < 0f) span += 1f;
            float position = t - start;
            if (position < 0f) position += 1f;
            float share = span > 1e-6f ? Mathf.Clamp01(position / span) : 0f;
            share = share * share * (3f - 2f * share);
            return Mathf.Lerp(KnotHeight(previous), KnotHeight(next), share);
        }

        private float KnotHeight(int knot)
        {
            return knot < _knotHeights.Count && _knotHeights[knot] > 0f ? _knotHeights[knot] : _height;
        }

        // Largest outward reach of a mesa face from its top edge, with a margin for the foot reads.
        private float MesaReach(float[] heights)
        {
            float height = _height;
            foreach (float value in heights)
            {
                height = Mathf.Max(height, value);
            }
            float slopeAngle = Mathf.Clamp(_mesa.SlopeAngle, 20f, 70f) * Mathf.Deg2Rad;
            float cliffAngle = Mathf.Clamp(_mesa.CliffAngle, 70f, 90f) * Mathf.Deg2Rad;
            float slope = height * _mesa.SlopeZone + _shape.FootDepth + 40f;
            float reach = slope / Mathf.Tan(slopeAngle) + height / Mathf.Max(0.05f, Mathf.Tan(cliffAngle));
            int benches = Mathf.CeilToInt(height / Mathf.Max(0.5f, Mathf.Min(_mesa.LayerThickness.x,
                _mesa.LayerThickness.y)) * _mesa.BenchShare);
            return reach + benches * _mesa.BenchWidth + _mesa.LedgeVariation + 10f;
        }

        // The ground that a build reads. A mesa spreads out past its top edge, so it reads the ground farther out.
        private Rect GroundRegion(Vector3[] outline, float[] heights)
        {
            return OutlineRect(outline, _mode == RockFormationMode.Mesa ? MesaReach(heights) : 10f);
        }

        private static Rect OutlineRect(Vector3[] points, float margin)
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

        private void Release()
        {
            _output?.Release();
            _output = null;
            _kitOutput?.Release();
            _kitOutput = null;
        }

        // A cave entrance that enabled after this formation loaded: the chunks near it load again.
        private void OnCaveEntrancesChanged(IReadOnlyList<Bounds> areas)
        {
            if (_output != null && _output.MissesEntrances(areas)) OnVirtualGeometryChanged();
        }

        // The virtual geometry lever changed: the rock loads again for the other path.
        private void OnVirtualGeometryChanged()
        {
            Release();
            LoadOrBuild();
        }
    }
}
