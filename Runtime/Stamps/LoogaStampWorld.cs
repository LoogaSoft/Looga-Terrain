using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using LoogaSoft.Instancing;
using LoogaSoft.Terrain.Geology;
using LoogaSoft.Terrain.Surface;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Jobs;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Serialization;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Root of a Looga stamp set. The terrains and the stamps are children of this object, at any depth. The heights of the
    /// terrains come only from the height modifiers (height stamps and spline paths), in hierarchy order, starting from
    /// height 0.
    /// </summary>
    /// <remarks>
    /// A full rebuild evaluates every terrain. A region update evaluates only the terrains that a world rectangle
    /// touches. Edges against terrains that are not evaluated again take the stored heights of those terrains.
    /// Spline distance fields stay cached between updates. The owner of a changed spline must be invalidated.
    /// Texture modifiers paint the alphamaps the same way. The world keeps the final layer and weight maps of each
    /// terrain for the edges of texture region updates.
    /// Placement modifiers (clear, object and detail stamps) place prefabs into an instance set that the world owns and
    /// paint the terrain detail layers. Path clears on spline paths remove placements near the paths.
    /// Looga terrain renderers and vegetation providers on the owned terrains follow height and alphamap writes through
    /// the Unity terrain callbacks. The world refreshes them after a layer list change and after detail writes.
    /// </remarks>
    [AddComponentMenu("Looga/Stamps/Stamp World")]
    [DisallowMultipleComponent]
    // OnDisable must also run in the editor, so that a domain reload or a closed scene releases the GPU caches.
    [ExecuteAlways]
    public sealed class LoogaStampWorld : MonoBehaviour
    {
        // Enabled worlds, in enable order. The editor updater reads this list on each tick without garbage.
        internal static readonly List<LoogaStampWorld> Enabled = new();

        /// <summary>The enabled stamp worlds, in enable order. Reading the list makes no garbage.</summary>
        public static IReadOnlyList<LoogaStampWorld> EnabledWorlds => Enabled;
        // Grows with each revision of a stamp object (modifiers, areas, water sources) and each changed region of a
        // texture source. The editor updater compares all modifiers with their last state only after a change.
        internal static int RevisionChanges;

        // The terrains that belong to the stamps. Each one is used only while it is under this object. The order stays the
        // same when the hierarchy changes, and the saved results of the stamps name the terrains by their index.
        [SerializeField, HideInInspector, FormerlySerializedAs("_terrains")]
        private UnityEngine.Terrain[] _addedTerrains = Array.Empty<UnityEngine.Terrain>();
        private readonly List<UnityEngine.Terrain> _newTerrains = new();
        // The added terrains under this object. Null = find them again.
        [NonSerialized] private UnityEngine.Terrain[] _ownedTerrains;
        // Position and size of the owned terrains at the last TakeTerrainChange. Null = not read yet.
        [NonSerialized] private Dictionary<UnityEngine.Terrain, TerrainPlace> _terrainPlaces;

        // Turned off only by scripts, for example for a long job.
        [SerializeField, HideInInspector] private bool _updateInEditor = true;
        // Holds and draws the placed objects. The world adds it to its own object on the first write.
        [SerializeField, HideInInspector] private InstanceSet _placementSet;

        // Detail layers that the detail stamps painted at the last placement write. The list is saved with the scene.
        // A full write after a script reload or a scene load has no stored placements, so the list tells it which
        // layers to clear when their stamps are gone. A layer that no stamp painted, for example a hand-painted
        // layer, is never in the list.
        [SerializeField, HideInInspector] private List<int> _paintedDetailLayers = new();

        private HeightStampEvaluator _evaluator;
        private TextureStampEvaluator _textureEvaluator;
        private PlacementEvaluator _placementEvaluator;
        private TerrainFieldMaps _fieldMaps;
        private PlacementFieldMaps _placementFieldMaps;
        // Tiles whose evaluation could not read prefab mesh vertices, and the time of the last refused read. They
        // update again later (TakeRefusedReadRetry).
        private Rect? _refusedReadArea;
        private double _refusedReadTime;
        private const double RefusedReadDelay = 2.0;
        private SurfaceFieldMaps _surfaceFields;
        // A placement update that places more terrains or waits for GPU readbacks.
        private PlacementUpdate _pendingPlacements;
        // Terrains that an update without waits places in one call. A whole-world update then spreads over several
        // editor ticks, so the GPU keeps up and the editor stays responsive. Most edits touch fewer terrains.
        private const int PlacementTilesPerCall = 4;
        private readonly Dictionary<UnityEngine.Terrain, RenderTexture> _outputs = new();
        private readonly HashSet<UnityEngine.Terrain> _unsynchronized = new();
        // Layer and weight maps of the last texture write, for the edges of region updates.
        private readonly Dictionary<UnityEngine.Terrain, TextureStampEvaluator.TileLayers> _textureLayers = new();
        private readonly HashSet<UnityEngine.Terrain> _texturesUnsynchronized = new();
        // True after a full texture rebuild in this scene load. A script reload keeps the value; the scene file does not.
        private bool _texturesRebuiltSinceLoad;
        // Placements and detail layers of the last placement write, for each terrain. Region updates replace the
        // terrains that they place again.
        private StampPlacements _storedPlacements;
#if UNITY_EDITOR
        // The placements of the last script domain that nothing needed yet: their file, and the objects in it.
        [NonSerialized] private string _keptPlacementsPath;
        [NonSerialized] private UnityEngine.Object[] _keptPlacementsObjects;
#endif
        // Height writes of UpdateRegionWithoutWait whose check of the samples outside the copied area is on the GPU.
        private readonly List<PendingHeights> _pendingHeights = new();
        // Modifiers of IsSnapshotReady, used again for each check. The rock face queue checks it for each build.
        private readonly List<LoogaHeightModifier> _snapshotModifiers = new();
        private long _peakTileLayerBytes;
        // Direction of the next tile sweep. See NextSweep.
        private bool _sweepBackward;
        // An update that a tool requested. All = the whole world.
        private bool _updateRequested;
        private bool _requestedAll;
        private Rect _requestedRegion;

        /// <summary>
        /// The terrains that the stamps change: the added terrains under this object. See <see cref="AddTerrains"/>.
        /// </summary>
        public IReadOnlyList<UnityEngine.Terrain> Terrains => OwnedTerrains;
        /// <summary>True when the terrains update in the editor when a stamp, spline or painted area changes.</summary>
        public bool UpdateInEditor => _updateInEditor;

        /// <summary>
        /// GPU memory for the cached spline distance fields of a world, in MB. In the editor it is a setting of the user
        /// (Preferences > LoogaSoft > Stamps).
        /// </summary>
        public static int DistanceFieldBudget { get; set; } = 256;

        /// <summary>GPU memory for the cached water fields of a world, in MB. See <see cref="DistanceFieldBudget"/>.</summary>
        public static int WaterFieldBudget { get; set; } = 128;

        /// <summary>True while changes wait for a region update. The editor updater sets it.</summary>
        /// <remarks>
        /// Not kept over a script reload: the reload kept it while the updater lost the work, and the world stayed
        /// "updating" with nothing scheduled.
        /// </remarks>
        [field: NonSerialized]
        public bool IsUpdating { get; internal set; }

        /// <summary>True while an update that <see cref="RequestUpdate"/> requested has not run.</summary>
        public bool HasRequestedUpdate => _updateRequested;

        /// <summary>True when the CPU heightmaps of all written terrains are synchronized.</summary>
        public bool HeightsSynchronized => _unsynchronized.Count == 0 && _pendingHeights.Count == 0;

        /// <summary>
        /// True while GPU checks of height writes without waits are open. They finish when the GPU has done the height
        /// work, so work that would wait for the GPU can start after them without a long wait.
        /// </summary>
        public bool HeightChecksPending => _pendingHeights.Count > 0;

        // Status displays: placed and total terrains of the pending placement update ((0, 0) without one), and the
        // terrains whose CPU heights wait for synchronization.
        internal Vector2Int PlacementProgress => _pendingPlacements == null ? Vector2Int.zero :
            new Vector2Int(_pendingPlacements.Run?.PlacedTiles ?? _pendingPlacements.TileCount,
                _pendingPlacements.TileCount);
        internal int UnsynchronizedHeightCount => _unsynchronized.Count;

        /// <summary>Raised after new heights are written to the terrains. The rectangle is the updated world XZ area.</summary>
        public event Action<Rect> HeightsUpdated;

        /// <summary>True when the CPU alphamaps of all written terrains are synchronized.</summary>
        public bool TexturesSynchronized => _texturesUnsynchronized.Count == 0;

        /// <summary>Raised after new alphamaps are written. The rectangle is the updated world XZ area.</summary>
        public event Action<Rect> TexturesUpdated;

        /// <summary>
        /// Raised after placements and detail layers are written: the instance set and the CPU detail layers are
        /// current. The rectangle is the updated world XZ area.
        /// </summary>
        public event Action<Rect> PlacementsUpdated;

        /// <summary>
        /// Raised by the editor updater at the start of each tick, before it compares the modifiers with their last
        /// state. A script that moves modifiers because of another edit, for example road knots that follow a pad,
        /// moves them here, so that one update applies both edits.
        /// </summary>
        public event Action BeforeChangeCapture;

        internal void RaiseBeforeChangeCapture()
        {
            BeforeChangeCapture?.Invoke();
        }

        /// <summary>
        /// Raised by the editor updater once after the changes of an edit are complete: the heights are written and
        /// synchronized to the CPU, and the textures and placements are written. The rectangle is the union of the
        /// updated world XZ areas. Generators that read the CPU heights or details, for example meshes on the ground,
        /// update here.
        /// </summary>
        public event Action<Rect> UpdateSettled;

        // Union of the areas updated since the last UpdateSettled.
        private Rect? _settleRegion;

        /// <summary>Adds an updated area to the next <see cref="UpdateSettled"/>. The editor updater calls it.</summary>
        internal void NoteUpdated(Rect region)
        {
            _settleRegion = _settleRegion.HasValue
                ? Rect.MinMaxRect(Mathf.Min(_settleRegion.Value.xMin, region.xMin),
                    Mathf.Min(_settleRegion.Value.yMin, region.yMin), Mathf.Max(_settleRegion.Value.xMax, region.xMax),
                    Mathf.Max(_settleRegion.Value.yMax, region.yMax))
                : region;
        }

        /// <summary>
        /// Raises <see cref="UpdateSettled"/> when an updated area waits and nothing of the update is open. Returns true
        /// when it raised the event.
        /// </summary>
        internal bool SettleIfComplete()
        {
            if (!_settleRegion.HasValue || IsUpdating || HasRequestedUpdate || !HeightsSynchronized ||
                PlacementsPending) return false;
            Rect region = _settleRegion.Value;
            _settleRegion = null;
            // The spline distance build textures are used only while fields build (256 MB at 2048).
            _evaluator?.DistanceFields.ReleaseScratch();
            UpdateSettled?.Invoke(region);
            return true;
        }

        /// <summary>
        /// Largest temporary GPU memory of one placed terrain since the last reset, in bytes: placement textures and the
        /// layer maps of the texture filter. Cached distance fields are not included.
        /// </summary>
        public long PlacementPeakBytes => (_placementEvaluator?.PeakTemporaryBytes ?? 0) + _peakTileLayerBytes;

        /// <summary>
        /// GPU memory of the stored layer and weight maps, in bytes. Maps that are only in their files take none.
        /// </summary>
        public long StoredTextureLayerBytes
        {
            get
            {
                long bytes = 0;
                foreach (TextureStampEvaluator.TileLayers tile in _textureLayers.Values)
                {
                    if (tile.Layers) bytes += tile.LayersMap.Bytes;
                    if (tile.Weights) bytes += tile.WeightsMap.Bytes;
                }
                return bytes;
            }
        }

        /// <summary>GPU memory of the cached spline distance fields, in bytes.</summary>
        public long CachedDistanceFieldBytes => _evaluator?.DistanceFields.CachedBytes ?? 0;

        /// <summary>Distance fields built and taken from the cache since the statistics were reset.</summary>
        public Vector2Int DistanceFieldStatistics => _evaluator == null ? Vector2Int.zero :
            new Vector2Int(_evaluator.DistanceFields.BuildCount, _evaluator.DistanceFields.CacheHits);

        /// <summary>GPU memory of the cached water fields, in bytes.</summary>
        public long CachedWaterFieldBytes => _evaluator?.WaterFields.CachedBytes ?? 0;

        /// <summary>Water fields built and taken from the cache since the statistics were reset.</summary>
        public Vector2Int WaterFieldStatistics => _evaluator == null ? Vector2Int.zero :
            new Vector2Int(_evaluator.WaterFields.BuildCount, _evaluator.WaterFields.CacheHits);

        private void OnEnable()
        {
            Enabled.Add(this);
            TerrainCallbacks.heightmapChanged += OnHeightmapChanged;
            TakeTextureLayersAfterReload();
            TakePlacementsAfterReload();
            TakeBaseHeightsAfterReload();
            TakeMissedSourcesAfterReload();
            if (!Application.isPlaying && _validBaseHeights.Count == 0) FindSavedBaseHeights?.Invoke(this);
            TerrainBaseHeights.Source = FindBaseHeights;
            TerrainBaseHeights.Settled = AreBaseHeightsSettled;
            TerrainBaseHeights.MatchesSave = () => HeightsMatchSave;
        }

        private void OnDisable()
        {
            Enabled.Remove(this);
            TerrainCallbacks.heightmapChanged -= OnHeightmapChanged;
#if UNITY_EDITOR
            StampMapWriter.Stop();
#endif
            if (Geology.GeneratedReloadHandover.Unloading)
            {
                StoreTextureLayersForReload();
                StorePlacementsForReload();
                // Heights without a complete check are not kept.
                foreach (BaseHeightCheck check in _baseHeightChecks) _provisionalBaseHeights.Add(check.Terrain);
                StoreBaseHeightsForReload();
                StoreMissedSourcesForReload();
            }
            else
            {
                SynchronizeBeforeClose();
            }
            ReleaseResources();
        }

        private void OnDestroy()
        {
            ForgetKeptPlacements();
        }

        #region Reload
        // The layer and weight maps are in render textures or in files, and both stay over a script reload. The next domain
        // takes them back, so the first texture edit after the reload updates only its region. Without the maps, the
        // first texture edit after each reload rebuilt all terrains (Kubera World: frames of 37 s and 24 s).
        [Serializable]
        private sealed class KeptTextureLayers
        {
            public string Version;
            public ulong[] Terrains;
            public StampMap.Kept[] Layers;
            public StampMap.Kept[] Weights;
        }

        private string TextureLayersKey => "LoogaSoft.Terrain.Stamps.TextureLayers." + GetEntityId();

        // The maps go to the next domain. ReleaseResources then does not release them.
        private void StoreTextureLayersForReload()
        {
            var kept = new List<TextureStampEvaluator.TileLayers>();
            foreach (KeyValuePair<UnityEngine.Terrain, TextureStampEvaluator.TileLayers> pair in _textureLayers)
            {
                if (pair.Key && pair.Value.HasContent)
                {
                    // Without them, the next placements evaluate the layers of the tile again.
                    pair.Value.ReleaseRawBorders();
                    kept.Add(pair.Value);
                }
                else
                {
                    pair.Value.Dispose();
                }
            }
            _textureLayers.Clear();
            if (kept.Count == 0) return;

            Geology.GeneratedReloadHandover.Store(TextureLayersKey, new KeptTextureLayers
            {
                Version = Geology.GeneratedReloadHandover.StampCodeVersion,
                Terrains = kept.ConvertAll(tile => Geology.GeneratedReloadHandover.Id(tile.Terrain)).ToArray(),
                Layers = kept.ConvertAll(tile => tile.LayersMap.Keep()).ToArray(),
                Weights = kept.ConvertAll(tile => tile.WeightsMap.Keep()).ToArray()
            });
        }

        // Takes the maps of the last domain. A change of the stamp code releases them, so the next texture edit
        // rebuilds all terrains with the new code.
        private void TakeTextureLayersAfterReload()
        {
            if (!Geology.GeneratedReloadHandover.TryTake(TextureLayersKey, out KeptTextureLayers kept) ||
                kept.Terrains == null || kept.Layers == null || kept.Weights == null) return;

            bool valid = kept.Version == Geology.GeneratedReloadHandover.StampCodeVersion;
            int count = Mathf.Min(kept.Terrains.Length, Mathf.Min(kept.Layers.Length, kept.Weights.Length));
            for (int i = 0; i < count; i++)
            {
                var terrain = Geology.GeneratedReloadHandover.Find<UnityEngine.Terrain>(kept.Terrains[i]);
                if (!valid || !terrain || !terrain.terrainData || Array.IndexOf(OwnedTerrains, terrain) < 0)
                {
                    StampMap.Release(kept.Layers[i], true);
                    StampMap.Release(kept.Weights[i], true);
                    continue;
                }
                RenderTextureDescriptor descriptor =
                    TextureStampEvaluator.MapDescriptor(TextureStampEvaluator.ControlResolution(terrain));
                StampMap layers = StampMap.Take(kept.Layers[i], descriptor, TextureStampEvaluator.TileLayers.LayersName,
                    true);
                StampMap weights = StampMap.Take(kept.Weights[i], descriptor,
                    TextureStampEvaluator.TileLayers.WeightsName, true);
                if (layers != null && weights != null)
                {
                    _textureLayers[terrain] = new TextureStampEvaluator.TileLayers(terrain, layers, weights);
                    continue;
                }
                layers?.Dispose();
                weights?.Dispose();
            }
        }

        // The heights without the raised ground are maps too. Without them, each reload evaluated all height
        // stamps of all terrains again (Kubera World: 0.6 s for each of 40 terrains). They follow the terrain heights,
        // which a reload also keeps: each height write drops them.
        [Serializable]
        private sealed class KeptBaseHeights
        {
            public ulong[] Terrains;
            public StampMap.Kept[] Heights;
        }

        // Area that an update wrote while a texture or placement stamp had no texture from its source. The result lacks
        // that stamp, or has its serialized texture. A script reload is such a time: the owner of the source can release
        // its textures before the open updates finish. The first change capture of the next domain sees the stamp with
        // its texture, so it finds no change (Kubera World 2026-12-22: the roads of one tile had the shoulders of an old
        // mask file in a player build). A scene restore without sceneOpened is another such time: the new sources have no
        // texture yet (Kubera World 2026-12-24: the restore after a player build).
        private Rect? _missedSources;

        [Serializable]
        private sealed class KeptMissedSources
        {
            public Rect Region;
        }

        private string MissedSourcesKey => "LoogaSoft.Terrain.Stamps.MissedSources." + GetEntityId();

        private void StoreMissedSourcesForReload()
        {
            if (!_missedSources.HasValue) return;
            Geology.GeneratedReloadHandover.Store(MissedSourcesKey, new KeptMissedSources { Region = _missedSources.Value });
            _missedSources = null;
        }

        private void TakeMissedSourcesAfterReload()
        {
            if (Geology.GeneratedReloadHandover.TryTake(MissedSourcesKey, out KeptMissedSources kept) && kept != null)
            {
                _missedSources = kept.Region;
            }
        }

        // Notes the region when a texture or placement stamp that touches it waits for its texture source.
        private void NoteMissedSources(Rect region)
        {
            if (Application.isPlaying || !FindMissedSource(region)) return;
            _missedSources = _missedSources.HasValue
                ? Rect.MinMaxRect(Mathf.Min(_missedSources.Value.xMin, region.xMin),
                    Mathf.Min(_missedSources.Value.yMin, region.yMin), Mathf.Max(_missedSources.Value.xMax, region.xMax),
                    Mathf.Max(_missedSources.Value.yMax, region.yMax))
                : region;
        }

        // The first stamp that touches the region and lacks the texture of its source, or null. An update writes complete
        // tiles, so a stamp counts when it touches a tile of the region.
        private Component FindMissedSource(Rect region)
        {
            List<StampTile> tiles = GetTiles(region);
            foreach (LoogaStampTextureSource source in GetComponentsInChildren<LoogaStampTextureSource>(false))
            {
                if (source.TryGetComponent(out LoogaTextureModifier texture) && texture.enabled &&
                    LoogaStampTextureSource.LacksTexture(texture) &&
                    TouchesAny(texture.GetCullRect(), tiles)) return texture;
                if (source.TryGetComponent(out LoogaPlacementModifier placement) && placement.enabled &&
                    LoogaStampTextureSource.LacksTexture(placement) &&
                    TouchesAny(placement.GetCullRect(), tiles)) return placement;
            }
            return null;
        }

        private static bool TouchesAny(Rect cull, List<StampTile> tiles)
        {
            foreach (StampTile tile in tiles)
            {
                if (StampMapping.Touches(cull, tile.WorldRect)) return true;
            }
            return false;
        }

        /// <summary>True while a texture or placement stamp of the world waits for the texture of its source.</summary>
        internal bool SourceTexturesWait => FindMissedSource(WorldRect());

        /// <summary>True while an area lacks a stamp whose texture source had no texture at the last write.</summary>
        internal bool HasMissedSources => _missedSources.HasValue;

        /// <summary>
        /// The name of a stamp that still lacks its source texture in the missed area. Null when all have their textures.
        /// </summary>
        internal string MissedSourceName
        {
            get
            {
                Component stamp = _missedSources.HasValue ? FindMissedSource(_missedSources.Value) : null;
                return stamp ? stamp.name : null;
            }
        }

        /// <summary>
        /// Takes the area that lacks stamps, when all stamps that touch it have their source textures again. The editor
        /// updater writes it again.
        /// </summary>
        internal bool TakeMissedSources(out Rect region)
        {
            region = _missedSources ?? default;
            if (!_missedSources.HasValue || FindMissedSource(region)) return false;
            _missedSources = null;
            return true;
        }

        /// <summary>
        /// Gives a world that enables the files of its saved base heights, when they are valid. The editor sets it. Rock
        /// that enables in the same scene load reads the heights, so this cannot wait for the first update.
        /// </summary>
        internal static Action<LoogaStampWorld> FindSavedBaseHeights;

        private string BaseHeightsKey => "LoogaSoft.Terrain.Stamps.BaseHeights." + GetEntityId();

        // Complete heights go to the next domain. ReleaseResources then does not release them.
        private void StoreBaseHeightsForReload()
        {
            var terrains = new List<ulong>();
            var heights = new List<StampMap.Kept>();
            foreach (UnityEngine.Terrain terrain in _validBaseHeights)
            {
                if (!terrain || _provisionalBaseHeights.Contains(terrain) ||
                    !_baseHeights.TryGetValue(terrain, out StampMap map) || !map.HasContent) continue;
                _baseHeights.Remove(terrain);
                terrains.Add(Geology.GeneratedReloadHandover.Id(terrain));
                heights.Add(map.Keep());
            }
            if (heights.Count == 0) return;
            Geology.GeneratedReloadHandover.Store(BaseHeightsKey, new KeptBaseHeights
            {
                Terrains = terrains.ToArray(), Heights = heights.ToArray()
            });
        }

        private void TakeBaseHeightsAfterReload()
        {
            if (!Geology.GeneratedReloadHandover.TryTake(BaseHeightsKey, out KeptBaseHeights kept) ||
                kept.Terrains == null || kept.Heights == null) return;

            int count = Mathf.Min(kept.Terrains.Length, kept.Heights.Length);
            for (int i = 0; i < count; i++)
            {
                var terrain = Geology.GeneratedReloadHandover.Find<UnityEngine.Terrain>(kept.Terrains[i]);
                if (!terrain || !terrain.terrainData || Array.IndexOf(OwnedTerrains, terrain) < 0)
                {
                    StampMap.Release(kept.Heights[i], false);
                    continue;
                }
                var tile = new StampTile(terrain);
                StampMap map = StampMap.Take(kept.Heights[i], HeightStampEvaluator.OutputDescriptor(tile),
                    HeightStampEvaluator.OutputName(tile), false);
                if (map == null) continue;
                AdoptBaseHeights(terrain, map);
                // Heights of other stamp code stay until a new evaluation shows if they differ.
                if (!Geology.GeneratedReloadHandover.SameStampCode) _provisionalBaseHeights.Add(terrain);
            }
        }

        /// <summary>Takes complete heights of a terrain without the raised ground. The world releases them later.</summary>
        internal void AdoptBaseHeights(UnityEngine.Terrain terrain, StampMap heights)
        {
            if (_baseHeights.TryGetValue(terrain, out StampMap old) && old != heights)
            {
                old.Dispose();
            }
            _baseHeights[terrain] = heights;
            _validBaseHeights.Add(terrain);
            _provisionalBaseHeights.Remove(terrain);
        }

        /// <summary>The complete heights of a terrain without the raised ground, or null when there are none now.</summary>
        internal StampMap CompleteBaseHeights(UnityEngine.Terrain terrain)
        {
            return _validBaseHeights.Contains(terrain) && !_provisionalBaseHeights.Contains(terrain) &&
                _baseHeights.TryGetValue(terrain, out StampMap heights) && heights.HasContent ? heights : null;
        }

        // The stored placements are managed data, so a script reload loses them. Without them, the first placement
        // update after each reload placed all terrains again in one frame (Kubera World: 22 s). The result goes to a
        // file in the Temp folder (about 240 MB), and the next domain reads it when something needs the placements.
        [Serializable]
        private sealed class KeptPlacements
        {
            public string Version;
            public string Path;
            // The entity ID values of the scene objects. The file refers to an object by its index in this list.
            public ulong[] Objects;
        }

        private string PlacementsKey => "LoogaSoft.Terrain.Stamps.Placements." + GetEntityId();

        private void StorePlacementsForReload()
        {
#if UNITY_EDITOR
            if (_keptPlacementsPath != null)
            {
                PassKeptPlacementsOn();
                return;
            }
            if (_storedPlacements == null || _pendingPlacements != null) return;

            // Unity empties the Temp folder at each start. The text of an entity ID has a colon, which is not valid here.
            string path = System.IO.Path.Combine(System.IO.Path.GetDirectoryName(Application.dataPath), "Temp",
                "LoogaStampWorld", Geology.GeneratedReloadHandover.Id(this) + ".placements");
            try
            {
                System.IO.Directory.CreateDirectory(System.IO.Path.GetDirectoryName(path));
                bool written;
                var objects = new List<ulong>();
                var indices = new Dictionary<UnityEngine.Object, int>();
                using (var writer = new System.IO.BinaryWriter(new System.IO.BufferedStream(
                           System.IO.File.Create(path), 1 << 20)))
                {
                    written = _storedPlacements.Write(writer, value =>
                    {
                        if (indices.TryGetValue(value, out int index)) return index;
                        index = objects.Count;
                        objects.Add(Geology.GeneratedReloadHandover.Id(value));
                        indices.Add(value, index);
                        return index;
                    });
                }
                if (!written) return;
                Geology.GeneratedReloadHandover.Store(PlacementsKey, new KeptPlacements
                {
                    Version = Geology.GeneratedReloadHandover.StampCodeVersion, Path = path,
                    Objects = objects.ToArray()
                });
            }
            catch (System.IO.IOException exception)
            {
                Debug.LogWarning("Looga Stamps: the placements could not be kept over the script reload (" +
                    exception.Message + "). The first placement update places all terrains again.", this);
            }
#endif
        }

        // The file stays closed until something needs the placements. Most reloads need only to know that there is a
        // result, and the placements are more than 200 MB of managed memory in a large world.
        private void TakePlacementsAfterReload()
        {
#if UNITY_EDITOR
            if (!Geology.GeneratedReloadHandover.TryTake(PlacementsKey, out KeptPlacements kept) ||
                string.IsNullOrEmpty(kept.Path) || !System.IO.File.Exists(kept.Path) || kept.Objects == null) return;

            _keptPlacementsPath = kept.Path;
            _keptPlacementsObjects = Array.ConvertAll(kept.Objects,
                Geology.GeneratedReloadHandover.Find<UnityEngine.Object>);
            if (kept.Version != Geology.GeneratedReloadHandover.StampCodeVersion || !KeptPlacementObjectsExist())
            {
                ForgetKeptPlacements();
            }
#endif
        }

#if UNITY_EDITOR
        // No update needed the placements in this domain, so the next domain gets the same file.
        private void PassKeptPlacementsOn()
        {
            if (_pendingPlacements != null || !KeptPlacementObjectsExist())
            {
                ForgetKeptPlacements();
                return;
            }
            Geology.GeneratedReloadHandover.Store(PlacementsKey, new KeptPlacements
            {
                Version = Geology.GeneratedReloadHandover.StampCodeVersion, Path = _keptPlacementsPath,
                Objects = Array.ConvertAll(_keptPlacementsObjects, Geology.GeneratedReloadHandover.Id)
            });
        }

        private bool KeptPlacementObjectsExist()
        {
            return Array.TrueForAll(_keptPlacementsObjects, item => item);
        }

        private void ReadKeptPlacements()
        {
            UnityEngine.Object[] objects = _keptPlacementsObjects;
            try
            {
                using var reader = new System.IO.BinaryReader(new System.IO.BufferedStream(
                    System.IO.File.OpenRead(_keptPlacementsPath), 1 << 20));
                _storedPlacements = StampPlacements.Read(reader,
                    index => index >= 0 && index < objects.Length ? objects[index] : null);
            }
            catch (System.IO.IOException)
            {
                // A short or unreadable file: the first placement update places all terrains again.
                _storedPlacements = null;
            }
            finally
            {
                ForgetKeptPlacements();
            }
        }
#endif

        private void ForgetKeptPlacements()
        {
#if UNITY_EDITOR
            if (_keptPlacementsPath == null) return;

            System.IO.File.Delete(_keptPlacementsPath);
            _keptPlacementsPath = null;
            _keptPlacementsObjects = null;
#endif
        }
        #endregion

        // The editor updater steps the maps in edit mode.
        private void Update()
        {
            if (Application.isPlaying)
            {
                StepSurfaceFields();
            }
        }

        // Every height write reports here, also a terrain brush or an undo outside the world.
        private void OnHeightmapChanged(UnityEngine.Terrain terrain, RectInt region, bool synchronized)
        {
            if (_surfaceFields == null || Array.IndexOf(OwnedTerrains, terrain) < 0) return;
            Rect changed = SampleRect(new StampTile(terrain), region);
            _fieldMaps?.InvalidateFlow(changed);
            _surfaceFields.MarkChanged(changed);
        }

        #region Terrains
        private UnityEngine.Terrain[] OwnedTerrains => _ownedTerrains ??= Array.FindAll(_addedTerrains, IsUnder);

        /// <summary>
        /// Replaces the terrains of the world. A terrain that is not under this object moves under it, into the child
        /// "Terrains" when there is one. Request an update after it. Their order is the tile order of seam averaging.
        /// </summary>
        public void SetTerrains(UnityEngine.Terrain[] terrains)
        {
            _addedTerrains = terrains ?? Array.Empty<UnityEngine.Terrain>();
            foreach (UnityEngine.Terrain terrain in _addedTerrains)
            {
                if (terrain && !IsUnder(terrain)) terrain.transform.SetParent(TerrainParent, true);
            }
            _ownedTerrains = null;
            _terrainPlaces = null;
            AdoptStoredPlacements(null);
            ReleaseResources();
        }

        /// <summary>
        /// Adds terrains under this object to the world. The stamps replace their heights, texture layers and details. With
        /// live updates, only the new terrains and the edges next to them update.
        /// </summary>
        public void AddTerrains(IEnumerable<UnityEngine.Terrain> terrains)
        {
            var added = new List<UnityEngine.Terrain>(_addedTerrains);
            added.RemoveAll(terrain => !terrain);
            foreach (UnityEngine.Terrain terrain in terrains)
            {
                if (terrain && IsUnder(terrain) && !added.Contains(terrain)) added.Add(terrain);
            }
            _addedTerrains = added.ToArray();
            _ownedTerrains = null;
        }

        /// <summary>Gets the terrains under this object that are not added yet. The stamps do not change them.</summary>
        public void GetNewTerrains(List<UnityEngine.Terrain> terrains)
        {
            GetComponentsInChildren(true, terrains);
            terrains.RemoveAll(terrain => Array.IndexOf(_addedTerrains, terrain) >= 0 || !terrain.terrainData ||
                !IsUnder(terrain));
        }

        /// <summary>Gets the added terrains that are not under this object now. The stamps do not change them.</summary>
        public void GetOutsideTerrains(List<UnityEngine.Terrain> terrains)
        {
            terrains.Clear();
            foreach (UnityEngine.Terrain terrain in _addedTerrains)
            {
                if (terrain && !IsUnder(terrain)) terrains.Add(terrain);
            }
        }

        /// <summary>Forgets the added terrains that are not under this object now. They keep their current state.</summary>
        public void ForgetOutsideTerrains()
        {
            _addedTerrains = Array.FindAll(_addedTerrains, IsUnder);
        }

        /// <summary>The object that holds the terrains of the world: the child "Terrains", or the world itself.</summary>
        internal Transform TerrainParent
        {
            get
            {
                Transform parent = transform.Find("Terrains");
                return parent ? parent : transform;
            }
        }

        private bool IsUnder(UnityEngine.Terrain terrain)
        {
            return terrain && terrain.GetComponentInParent<LoogaStampWorld>(true) == this;
        }

        // A terrain without heights, painted layers, details or trees, so the stamps replace nothing.
        private static bool IsBlank(TerrainData data)
        {
            // The bounds of flat ground are 0.1 mm higher than the ground.
            return data.bounds.max.y < 0.001f && data.alphamapLayers <= 1 && data.detailPrototypes.Length == 0 &&
                data.treeInstanceCount == 0;
        }

        /// <summary>
        /// Adds the new terrains under this object that are blank. Returns the number of the other new terrains: they hold
        /// work that the stamps would replace, so the user adds them in the inspector.
        /// </summary>
        internal int AddBlankTerrains(out bool added)
        {
            added = false;
            GetNewTerrains(_newTerrains);
            if (_newTerrains.Count == 0) return 0;
            List<UnityEngine.Terrain> blank = _newTerrains.FindAll(terrain => IsBlank(terrain.terrainData));
            added = blank.Count > 0;
            if (added) AddTerrains(blank);
            return _newTerrains.Count - blank.Count;
        }

        /// <summary>
        /// Finds the terrains of the world again. Returns the area of the terrains that are new, moved or gone since the
        /// last call, or null. The first call only stores them. The results of gone and moved terrains are dropped.
        /// </summary>
        internal Rect? TakeTerrainChange()
        {
            Dictionary<UnityEngine.Terrain, TerrainPlace> previous = _terrainPlaces;
            if (previous != null && SamePlaces(previous)) return null;

            _ownedTerrains = null;
            _terrainPlaces = new Dictionary<UnityEngine.Terrain, TerrainPlace>();
            foreach (UnityEngine.Terrain terrain in OwnedTerrains)
            {
                if (terrain.terrainData) _terrainPlaces[terrain] = new TerrainPlace(terrain);
            }
            if (previous == null) return null;

            Rect? changed = null;
            foreach (KeyValuePair<UnityEngine.Terrain, TerrainPlace> pair in _terrainPlaces)
            {
                if (!previous.TryGetValue(pair.Key, out TerrainPlace place) || !place.Equals(pair.Value))
                {
                    changed = Union(changed, pair.Value.Rect);
                }
            }
            var gone = new List<UnityEngine.Terrain>();
            foreach (KeyValuePair<UnityEngine.Terrain, TerrainPlace> pair in previous)
            {
                if (_terrainPlaces.TryGetValue(pair.Key, out TerrainPlace place) && place.Equals(pair.Value)) continue;
                changed = Union(changed, pair.Value.Rect);
                gone.Add(pair.Key);
            }
            Forget(gone);
            // The terrains next to the area update their edges.
            return changed.HasValue ? Grow(changed.Value, 1f) : null;
        }

        private bool SamePlaces(Dictionary<UnityEngine.Terrain, TerrainPlace> places)
        {
            int count = 0;
            foreach (UnityEngine.Terrain terrain in _addedTerrains)
            {
                if (!IsUnder(terrain) || !terrain.terrainData) continue;
                if (!places.TryGetValue(terrain, out TerrainPlace place) || !place.Equals(new TerrainPlace(terrain)))
                {
                    return false;
                }
                count++;
            }
            return count == places.Count;
        }

        // Drops the stored results of terrains, and the objects that the stamps placed on them.
        private void Forget(List<UnityEngine.Terrain> terrains)
        {
            if (terrains.Count == 0) return;
            foreach (UnityEngine.Terrain terrain in terrains)
            {
                ForgetTextureLayers(terrain);
                if (_baseHeights.Remove(terrain, out StampMap heights)) heights.Dispose();
                _validBaseHeights.Remove(terrain);
                _provisionalBaseHeights.Remove(terrain);
            }
            if (!HasStoredPlacements) return;
            CancelPendingPlacements();
            if (StoredPlacements == null) return;
            StoredPlacements.Remove(terrains);
            WritePlacements(StoredPlacements);
        }

        private static Rect Union(Rect? a, Rect b)
        {
            return a.HasValue ? Rect.MinMaxRect(Mathf.Min(a.Value.xMin, b.xMin), Mathf.Min(a.Value.yMin, b.yMin),
                Mathf.Max(a.Value.xMax, b.xMax), Mathf.Max(a.Value.yMax, b.yMax)) : b;
        }

        private readonly struct TerrainPlace : IEquatable<TerrainPlace>
        {
            private readonly Vector3 _position;
            private readonly Vector3 _size;

            internal TerrainPlace(UnityEngine.Terrain terrain)
            {
                _position = terrain.GetPosition();
                _size = terrain.terrainData.size;
            }

            internal Rect Rect => new(_position.x, _position.z, _size.x, _size.z);

            public bool Equals(TerrainPlace other)
            {
                return _position == other._position && _size == other._size;
            }
        }
        #endregion

        /// <summary>Turns the live updates in the editor on or off. The scene keeps the value.</summary>
        public void SetUpdateInEditor(bool update)
        {
            _updateInEditor = update;
        }

        /// <summary>
        /// Requests an update of heights, textures and placements in a world XZ rectangle, or of all terrains when the
        /// region is null. Tools use it after changes that the editor updater does not compare. The editor updater runs
        /// the update in its next tick when <see cref="UpdateInEditor"/> is on.
        /// </summary>
        public void RequestUpdate(Rect? region = null)
        {
            if (!region.HasValue || _requestedAll)
            {
                _requestedAll = true;
            }
            else if (_updateRequested)
            {
                Rect a = _requestedRegion, b = region.Value;
                _requestedRegion = Rect.MinMaxRect(Mathf.Min(a.xMin, b.xMin), Mathf.Min(a.yMin, b.yMin),
                    Mathf.Max(a.xMax, b.xMax), Mathf.Max(a.yMax, b.yMax));
            }
            else
            {
                _requestedRegion = region.Value;
            }
            _updateRequested = true;
        }

        /// <summary>Takes the requested update. False when none is waiting.</summary>
        internal bool TakeRequestedUpdate(out Rect region)
        {
            region = _requestedAll ? WorldRect() : _requestedRegion;
            bool requested = _updateRequested;
            _updateRequested = false;
            _requestedAll = false;
            return requested;
        }

        /// <summary>
        /// Uses an existing instance set for the placements, for example the set of an earlier placement system. The next
        /// placement write replaces the entries of other owners in it.
        /// </summary>
        public void SetPlacementSet(InstanceSet set)
        {
            _placementSet = set;
            AdoptStoredPlacements(null);
        }

        /// <summary>
        /// Takes a copy of the instance set with the same placements in world space. The stored placements stay valid.
        /// </summary>
        internal void MovePlacementSet(InstanceSet copy)
        {
            _placementSet = copy;
        }

        /// <summary>
        /// Gets the objects under this object that have a stamp. The value is true when a stamp of the object is active.
        /// </summary>
        internal void GetStampObjects(Dictionary<GameObject, bool> stamps)
        {
            stamps.Clear();
            Add(GetComponentsInChildren<LoogaHeightModifier>(true));
            Add(GetComponentsInChildren<LoogaTextureModifier>(true));
            Add(GetComponentsInChildren<LoogaPlacementModifier>(true));
            Add(GetComponentsInChildren<LoogaPathClear>(true));

            void Add(MonoBehaviour[] modifiers)
            {
                foreach (MonoBehaviour modifier in modifiers)
                {
                    stamps.TryGetValue(modifier.gameObject, out bool active);
                    stamps[modifier.gameObject] = active || modifier.isActiveAndEnabled;
                }
            }
        }

        /// <summary>Gets the active height modifiers in apply order.</summary>
        public void GetHeightModifiers(List<LoogaHeightModifier> modifiers)
        {
            GetComponentsInChildren(false, modifiers);
            // A stamp that waits for the textures of its texture source has no result yet. Without the skip, a Min
            // stamp with an empty texture would cut its whole area down to its bottom.
            modifiers.RemoveAll(modifier => !modifier.enabled || !modifier.IsReady ||
                LoogaStampTextureSource.Waits(modifier));
        }

        #region Data upgrade
        // True after the stamps of this world were checked for data of an older version.
        [NonSerialized] private bool _stampDataChecked;

        /// <summary>
        /// Converts stamps that an older version saved, one time after a load in the editor: slope limits to true angles, the
        /// tree clear of a path clear to its object clear, and the distance of a spline area to the distance that it really
        /// had. The scene must be saved to keep the result.
        /// </summary>
        internal void UpgradeStampData()
        {
#if UNITY_EDITOR
            if (_stampDataChecked || Application.isPlaying) return;
            _stampDataChecked = true;
            StampUpgrade upgrade = CreateStampUpgrade();
            var changed = new List<Component>();
            foreach (LoogaTextureModifier modifier in GetComponentsInChildren<LoogaTextureModifier>(true))
            {
                if (modifier.UpgradeData(upgrade)) changed.Add(modifier);
            }
            foreach (LoogaPlacementModifier modifier in GetComponentsInChildren<LoogaPlacementModifier>(true))
            {
                if (modifier.UpgradeData(upgrade)) changed.Add(modifier);
            }
            foreach (LoogaPathClear clear in GetComponentsInChildren<LoogaPathClear>(true))
            {
                if (clear.UpgradeData()) changed.Add(clear);
            }
            foreach (LoogaSplineArea area in GetComponentsInChildren<LoogaSplineArea>(true))
            {
                if (area.UpgradeData()) changed.Add(area);
            }
            if (changed.Count == 0) return;
            foreach (Component component in changed)
            {
                UnityEditor.EditorUtility.SetDirty(component);
                UnityEditor.PrefabUtility.RecordPrefabInstancePropertyModifications(component);
            }
            Debug.Log("Looga Stamps: converted " + changed.Count + " stamps of '" + name + "' from an older version. Save " +
                "the scene to keep the result.", this);
#endif
        }

#if UNITY_EDITOR
        // Old slope values depended on the terrain size and height. The most common size of the world stands for all.
        private StampUpgrade CreateStampUpgrade()
        {
            var counts = new Dictionary<Vector2, int>();
            Vector2 common = new Vector2(1000f, 4000f);
            int most = 0;
            foreach (StampTile tile in GetTiles(null))
            {
                var size = new Vector2(tile.Size.x, tile.RealHeight);
                counts.TryGetValue(size, out int count);
                counts[size] = ++count;
                if (count <= most) continue;
                most = count;
                common = size;
            }
            return new StampUpgrade(common.x, common.y);
        }
#endif
        #endregion

        #region Evaluation
        /// <summary>
        /// Evaluates all modifiers into new 16-bit textures, one for each terrain. The terrains do not change.
        /// </summary>
        /// <returns>The heights. The caller must dispose them.</returns>
        public StampHeights EvaluateHeights()
        {
            List<StampTile> tiles = GetTiles(null);
            var outputs = new RenderTexture[tiles.Count];
            for (int i = 0; i < tiles.Count; i++)
            {
                outputs[i] = HeightStampEvaluator.CreateOutput(tiles[i]);
            }
            Evaluate(tiles, outputs);
            return new StampHeights(tiles.ConvertAll(tile => tile.Terrain).ToArray(), outputs, true);
        }

        /// <summary>
        /// A hash of the enabled modifiers before a snapshot and their revisions. It changes when the set of modifiers
        /// changes or one of them changes its settings or textures. A move does not change it.
        /// </summary>
        internal ulong SnapshotSignature(LoogaHeightSnapshot snapshot)
        {
            var modifiers = new List<LoogaHeightModifier>();
            GetHeightModifiers(modifiers);
            ulong hash = 14695981039346656037UL;
            foreach (LoogaHeightModifier modifier in modifiers)
            {
                if (modifier == snapshot) break;
                hash = (hash ^ (uint)RuntimeHelpers.GetHashCode(modifier)) * 1099511628211UL;
                hash = (hash ^ (uint)modifier.Revision) * 1099511628211UL;
            }
            return hash;
        }

        /// <summary>
        /// False while the heights at a snapshot are incomplete: a stamp before it waits for its textures, or the world
        /// waits for an update. After a script reload, scripts set the stamp textures again in their first updates.
        /// </summary>
        internal bool IsSnapshotReady(LoogaHeightSnapshot snapshot)
        {
            if (IsUpdating || HasRequestedUpdate) return false;
            List<LoogaHeightModifier> modifiers = _snapshotModifiers;
            GetComponentsInChildren(false, modifiers);
            foreach (LoogaHeightModifier modifier in modifiers)
            {
                if (modifier == snapshot) break;
                if (!modifier.enabled) continue;
                if (!modifier.IsReady || LoogaStampTextureSource.Waits(modifier)) return false;
            }
            return true;
        }

        /// <summary>The terrains whose tiles touch a world XZ region, in tile order.</summary>
        internal void GetTerrains(Rect worldRegion, List<UnityEngine.Terrain> terrains)
        {
            terrains.Clear();
            foreach (StampTile tile in GetTiles(worldRegion))
            {
                terrains.Add(tile.Terrain);
            }
        }

        /// <summary>
        /// Evaluates the terrains that a world XZ rectangle touches up to a snapshot: only the modifiers before the
        /// snapshot apply. The terrains do not change. Authoring tools use it to read the ground before a later stamp,
        /// for example the level of a pad from the ground before the pads, without a change and a wait.
        /// </summary>
        /// <param name="snapshot">An enabled snapshot of this world. It needs no limits.</param>
        /// <returns>The heights at the snapshot. The caller must dispose them.</returns>
        public StampHeights ReadSnapshot(LoogaHeightSnapshot snapshot, Rect worldRegion)
        {
            var modifiers = new List<LoogaHeightModifier>();
            GetHeightModifiers(modifiers);
            int index = modifiers.IndexOf(snapshot);
            if (index < 0)
            {
                throw new ArgumentException("The snapshot is not an enabled modifier of this stamp world.",
                    nameof(snapshot));
            }
            modifiers.RemoveRange(index, modifiers.Count - index);
            List<StampTile> tiles = GetTiles(worldRegion);
            var outputs = new RenderTexture[tiles.Count];
            for (int i = 0; i < tiles.Count; i++)
            {
                outputs[i] = HeightStampEvaluator.CreateOutput(tiles[i]);
            }
            Evaluate(tiles, outputs, modifiers);
            return new StampHeights(tiles.ConvertAll(tile => tile.Terrain).ToArray(), outputs, true);
        }

        /// <summary>
        /// Evaluates all modifiers, writes the heights into the terrains and synchronizes the CPU heights. The tile
        /// textures are released after the write. Region updates keep the textures of the tiles they write for the next
        /// update.
        /// </summary>
        /// <param name="reuseDistanceFields">False builds every spline distance field and water field again.</param>
        public void RebuildHeights(bool reuseDistanceFields = false)
        {
            if (!reuseDistanceFields)
            {
                ClearDistanceFields();
            }
            Rect all = WorldRect();
            Write(GetTiles(null), all);
            ReleaseOutputs();
            SynchronizeHeights();
        }

        /// <summary>
        /// Evaluates the terrains that a world XZ rectangle touches and writes them. The CPU heights stay
        /// unsynchronized until <see cref="SynchronizeHeights"/>.
        /// </summary>
        /// <returns>The number of terrains written.</returns>
        public int UpdateRegion(Rect worldRegion)
        {
            List<StampTile> tiles = GetTiles(worldRegion);
            if (tiles.Count == 0) return 0;
            Write(tiles, worldRegion);
            return tiles.Count;
        }

        /// <summary>
        /// Like <see cref="UpdateRegion"/>, but without a wait for the GPU. The samples that the region can change are
        /// copied at once. A GPU check then finds changed samples outside them; <see cref="CompletePendingHeights"/>
        /// copies those when the check is done. Until then, <see cref="HeightsSynchronized"/> is false.
        /// </summary>
        /// <remarks>
        /// A wait for the GPU also waits for the frame that the GPU is still rendering, which in the editor can take much
        /// longer than the height work.
        /// </remarks>
        /// <returns>The number of terrains written.</returns>
        public int UpdateRegionWithoutWait(Rect worldRegion)
        {
            List<StampTile> tiles = GetTiles(worldRegion);
            if (tiles.Count == 0) return 0;
            var outputs = new RenderTexture[tiles.Count];
            for (int i = 0; i < tiles.Count; i++)
            {
                outputs[i] = GetOutput(tiles[i]);
            }
            SupersedePendingHeights(tiles);
            Evaluate(tiles, outputs);
            var copied = new RectInt[tiles.Count];
            for (int i = 0; i < tiles.Count; i++)
            {
                copied[i] = RegionSamples(tiles[i], worldRegion);
            }
            using (StampSections.Measure(StampSection.HeightCopy))
            {
                CopyChangedHeights(tiles, outputs, copied);
            }
            // The check runs after the copy on the GPU, so it finds only the changed samples outside the copied area.
            _pendingHeights.Add(new PendingHeights
            {
                Check = _evaluator.RequestChangedAreas(tiles, outputs),
                Tiles = tiles,
                Outputs = outputs,
                Superseded = new bool[tiles.Count]
            });
            NotifyHeightsUpdated(worldRegion);
            return tiles.Count;
        }

        /// <summary>
        /// Copies the changed samples that finished checks of <see cref="UpdateRegionWithoutWait"/> found. It does not
        /// wait: unfinished checks stay for a later call.
        /// </summary>
        public void CompletePendingHeights()
        {
            for (int index = 0; index < _pendingHeights.Count;)
            {
                PendingHeights pending = _pendingHeights[index];
                if (!pending.Check.IsDone)
                {
                    index++;
                    continue;
                }
                _pendingHeights.RemoveAt(index);
                RectInt[] areas;
                try
                {
                    // The area of the edit is already copied. Scattered samples far from it are rounding, and their bounds
                    // covered most of a tile, so roads, rocks and caves there were built again for no change.
                    areas = pending.Check.Read(true);
                }
                finally
                {
                    pending.Check.Dispose();
                }
                Rect? changed = null;
                for (int i = 0; i < pending.Tiles.Count; i++)
                {
                    StampTile tile = pending.Tiles[i];
                    if (pending.Superseded[i] || areas[i].width <= 0 || !tile.Terrain || !pending.Outputs[i])
                    {
                        areas[i] = default;
                        continue;
                    }
                    Rect world = SampleRect(tile, areas[i]);
                    changed = changed.HasValue ? Rect.MinMaxRect(Mathf.Min(changed.Value.xMin, world.xMin),
                        Mathf.Min(changed.Value.yMin, world.yMin), Mathf.Max(changed.Value.xMax, world.xMax),
                        Mathf.Max(changed.Value.yMax, world.yMax)) : world;
                }
                if (!changed.HasValue) continue;
                CopyChangedHeights(pending.Tiles, pending.Outputs, areas);
                NotifyHeightsUpdated(changed.Value);
            }
        }

        // Waits for the GPU checks of UpdateRegionWithoutWait and copies their results. Tests and the editor updater
        // (before a script reload) use it.
        internal void WaitForPendingHeights()
        {
            foreach (PendingHeights pending in _pendingHeights)
            {
                pending.Check.Wait();
            }
            CompletePendingHeights();
        }

        private sealed class PendingHeights
        {
            internal HeightStampEvaluator.ChangeCheck Check;
            internal List<StampTile> Tiles;
            internal RenderTexture[] Outputs;
            // A later write of the tile replaces its output and checks it again.
            internal bool[] Superseded;
        }

        private void SupersedePendingHeights(List<StampTile> tiles)
        {
            foreach (PendingHeights pending in _pendingHeights)
            {
                for (int i = 0; i < pending.Tiles.Count; i++)
                {
                    if (tiles.Exists(tile => tile.Terrain == pending.Tiles[i].Terrain))
                    {
                        pending.Superseded[i] = true;
                    }
                }
            }
        }

        private void DropPendingHeights()
        {
            foreach (PendingHeights pending in _pendingHeights)
            {
                pending.Check.Dispose();
            }
            _pendingHeights.Clear();
        }

        // Heightmap samples of a tile that a world rectangle can change, with a margin of two samples.
        private static RectInt RegionSamples(in StampTile tile, Rect region)
        {
            float spacingX = tile.Size.x / (tile.Resolution - 1);
            float spacingZ = tile.Size.z / (tile.Resolution - 1);
            int xMin = Mathf.Clamp(Mathf.FloorToInt((region.xMin - tile.Position.x) / spacingX) - 2, 0, tile.Resolution);
            int zMin = Mathf.Clamp(Mathf.FloorToInt((region.yMin - tile.Position.z) / spacingZ) - 2, 0, tile.Resolution);
            int xMax = Mathf.Clamp(Mathf.CeilToInt((region.xMax - tile.Position.x) / spacingX) + 3, 0, tile.Resolution);
            int zMax = Mathf.Clamp(Mathf.CeilToInt((region.yMax - tile.Position.z) / spacingZ) + 3, 0, tile.Resolution);
            return new RectInt(xMin, zMin, xMax - xMin, zMax - zMin);
        }

        // World XZ rectangle of a sample rectangle of a tile.
        private static Rect SampleRect(in StampTile tile, RectInt samples)
        {
            float spacingX = tile.Size.x / (tile.Resolution - 1);
            float spacingZ = tile.Size.z / (tile.Resolution - 1);
            return Rect.MinMaxRect(tile.Position.x + samples.xMin * spacingX, tile.Position.z + samples.yMin * spacingZ,
                tile.Position.x + (samples.xMax - 1) * spacingX, tile.Position.z + (samples.yMax - 1) * spacingZ);
        }

        /// <summary>Synchronizes the CPU heightmaps (collision, height queries) of all written terrains.</summary>
        public void SynchronizeHeights()
        {
            SynchronizeHeights(int.MaxValue);
        }

        /// <summary>
        /// Synchronizes the CPU heightmaps of at most <paramref name="maxTerrains"/> written terrains, so that an editor
        /// tick stays short. Each terrain reads back only its written area; a full 2049 heightmap takes about 0.2 s.
        /// </summary>
        /// <returns>True when all written terrains are synchronized.</returns>
        public bool SynchronizeHeights(int maxTerrains)
        {
            CompletePendingHeights();
            var done = new List<UnityEngine.Terrain>();
            foreach (UnityEngine.Terrain terrain in _unsynchronized)
            {
                if (done.Count >= maxTerrains) break;
                if (terrain && terrain.terrainData)
                {
                    using (StampSections.Measure(StampSection.HeightSync))
                    {
                        terrain.terrainData.SyncHeightmap();
                    }
                }
                done.Add(terrain);
            }
            foreach (UnityEngine.Terrain terrain in done)
            {
                _unsynchronized.Remove(terrain);
            }
            return _unsynchronized.Count == 0 && _pendingHeights.Count == 0;
        }

        /// <summary>
        /// Removes the cached fields of one spline area, spline path or water area, on all terrains or on the terrains
        /// that a world XZ rectangle touches.
        /// </summary>
        public void InvalidateDistanceFields(UnityEngine.Object owner, Rect? worldRegion = null)
        {
            if (!owner || _evaluator == null) return;
            if (owner is LoogaWaterArea area)
            {
                _evaluator.WaterFields.Invalidate(area, worldRegion);
            }
            else
            {
                _evaluator.DistanceFields.Invalidate(owner, worldRegion);
            }
        }

        /// <summary>Removes all cached spline distance fields and water fields.</summary>
        public void ClearDistanceFields()
        {
            _evaluator?.DistanceFields.ClearCache();
            _evaluator?.WaterFields.ClearCache();
        }

        public void ResetDistanceFieldStatistics()
        {
            _evaluator?.DistanceFields.ResetStatistics();
            _evaluator?.WaterFields.ResetStatistics();
        }

        public void ResetPlacementPeakBytes()
        {
            _placementEvaluator?.ResetPeakTemporaryBytes();
            _peakTileLayerBytes = 0;
        }

        /// <summary>
        /// Releases the GPU resources: evaluators, cached distance fields, smooth stamp rings, tile textures and stored
        /// layer maps. The next texture region update rebuilds all terrains.
        /// </summary>
        public void ReleaseResources()
        {
            ReleaseTextureLayers();
            _pendingPlacements = null;
            _placementEvaluator?.Dispose();
            _placementEvaluator = null;
            _textureEvaluator?.Dispose();
            _textureEvaluator = null;
            _surfaceFields?.Dispose();
            _surfaceFields = null;
            _fieldMaps?.Dispose();
            _fieldMaps = null;
            _placementFieldMaps?.Dispose();
            _placementFieldMaps = null;
            _evaluator?.Dispose();
            _evaluator = null;
            ReleaseBaseHeights();
            ReleaseOutputs();
            StampMap.ReleaseUpload();
        }

        /// <summary>
        /// Releases the GPU memory that the world can build again when it needs it: the cached spline and water distance
        /// fields and the idle placement atlases. Call it when GPU memory is short, for example after a failed readback.
        /// </summary>
        /// <returns>The GPU memory released, in bytes.</returns>
        public long ReleaseCachedFields()
        {
            long bytes = 0;
            if (_evaluator != null)
            {
                bytes += _evaluator.DistanceFields.CachedBytes + _evaluator.WaterFields.CachedBytes;
                _evaluator.DistanceFields.ClearCache();
                _evaluator.WaterFields.ClearCache();
            }
            if (_placementEvaluator != null)
            {
                bytes += _placementEvaluator.ReleaseIdleAtlases();
            }
            return bytes;
        }

        /// <summary>
        /// Releases the GPU working memory that the next update makes again when it needs it: the height outputs of the
        /// written tiles, the work textures and the idle placement atlases. With <paramref name="caches"/>, also the
        /// neighbourhood rings and the cached distance and water fields (<see cref="ReleaseCachedFields"/>): the next
        /// update then builds them again and takes longer. The stored texture layer maps stay. The results do not change.
        /// It releases nothing while an update is open.
        /// </summary>
        /// <returns>The GPU memory released, in bytes.</returns>
        internal long ReleaseWorkingMemory(bool caches)
        {
            if (!IsIdle) return 0;

            long bytes = caches ? ReleaseCachedFields() : _placementEvaluator?.ReleaseIdleAtlases() ?? 0;
            if (_evaluator != null)
            {
                bytes += _evaluator.ReleaseWorkTextures(caches);
            }
            foreach (RenderTexture output in _outputs.Values)
            {
                if (output) bytes += 2L * output.width * output.height;
            }
            ReleaseOutputs();
            return bytes;
        }

        /// <summary>True when no update of the world is open or requested.</summary>
        internal bool IsIdle => !IsUpdating && !HasRequestedUpdate && HeightsSynchronized && !PlacementsPending &&
            !_settleRegion.HasValue;

        /// <summary>All stored maps of the world: the base heights, the texture layers and their weights.</summary>
        internal IEnumerable<StampMap> StoredMaps
        {
            get
            {
                foreach (StampMap map in _baseHeights.Values) yield return map;
                foreach (TextureStampEvaluator.TileLayers tile in _textureLayers.Values)
                {
                    yield return tile.LayersMap;
                    yield return tile.WeightsMap;
                }
            }
        }

#if UNITY_EDITOR
        /// <summary>
        /// Releases the GPU memory of the stored maps. A map that has no file yet gets one in the Temp folder first, in the
        /// next editor updates (<see cref="StampMapWriter"/>). The next reader of a map gets it back from its file, with
        /// the same bytes. It releases nothing while an update or a check of the base heights is open.
        /// </summary>
        /// <returns>The GPU memory released now, in bytes.</returns>
        internal long ReleaseMaps()
        {
            if (Application.isPlaying || !IsIdle || BaseHeightChecksOpen) return 0;

            foreach (UnityEngine.Terrain terrain in new List<UnityEngine.Terrain>(_baseHeights.Keys))
            {
                // Out of date: the next reader evaluates these heights again.
                if (_validBaseHeights.Contains(terrain)) continue;
                _baseHeights[terrain].Dispose();
                _baseHeights.Remove(terrain);
            }
            long bytes = 0;
            foreach (StampMap map in StoredMaps)
            {
                if (!map.Texture) continue;
                if (map.FilePath != null)
                {
                    bytes += map.ReleaseTexture();
                }
                else
                {
                    StampMapWriter.Add(this, map);
                }
            }
            StampMap.ReleaseUpload();
            return bytes;
        }
#endif

        private void ReleaseOutputs()
        {
            DropPendingHeights();
            foreach (RenderTexture output in _outputs.Values)
            {
                if (!output) continue;
                output.Release();
                DestroyImmediate(output);
            }
            _outputs.Clear();
        }

        private void Write(List<StampTile> tiles, Rect region)
        {
            SupersedePendingHeights(tiles);
            var outputs = new RenderTexture[tiles.Count];
            for (int i = 0; i < tiles.Count; i++)
            {
                outputs[i] = GetOutput(tiles[i]);
            }
            Evaluate(tiles, outputs);
            // Only the changed samples of a tile are copied. The CPU synchronization then reads back only that area
            // (a 400 x 560 area: 18 ms; a full 2049 heightmap: 0.18 s, in the scene up to 0.4 s). A tile with unchanged
            // heights keeps its terrain data and needs no synchronization.
            RectInt[] changed;
            using (StampSections.Measure(StampSection.HeightCompare))
            {
                changed = _evaluator.FindChangedAreas(tiles, outputs);
            }
            using (StampSections.Measure(StampSection.HeightCopy))
            {
                CopyChangedHeights(tiles, outputs, changed);
            }
            NotifyHeightsUpdated(region);
        }

        /// <summary>
        /// True after the editor load took a saved result with the same scene file, terrain files and stamp code, until the
        /// next height write.
        /// </summary>
        internal bool HeightsMatchSave { get; set; }

        private void NotifyHeightsUpdated(Rect region)
        {
            HeightsMatchSave = false;
            _fieldMaps?.InvalidateFlow(region);
            HeightsUpdated?.Invoke(region);
            TerrainBaseHeights.RaiseChanged(region);
        }

        private void CopyChangedHeights(List<StampTile> tiles, RenderTexture[] outputs, RectInt[] changed)
        {
            RenderTexture previous = RenderTexture.active;
            try
            {
                for (int i = 0; i < tiles.Count; i++)
                {
                    if (changed[i].width <= 0) continue;
                    TerrainData data = tiles[i].Terrain.terrainData;
                    RenderTexture.active = outputs[i];
                    data.CopyActiveRenderTextureToHeightmap(changed[i], changed[i].position,
                        TerrainHeightmapSyncControl.None);
                    _unsynchronized.Add(tiles[i].Terrain);
                }
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        // Null modifiers: all enabled modifiers of the world.
        private void Evaluate(List<StampTile> tiles, RenderTexture[] outputs, List<LoogaHeightModifier> modifiers = null,
            bool averageSeams = true)
        {
            using StampSections.Scope section = StampSections.Measure(StampSection.HeightEvaluation);
            _evaluator ??= new HeightStampEvaluator();
            SetFieldBudgets();
            bool final = modifiers == null;
            if (modifiers == null)
            {
                modifiers = new List<LoogaHeightModifier>();
                GetHeightModifiers(modifiers);
            }
            _evaluator.BeginPass();
            try
            {
                if (modifiers.Exists(modifier => modifier is LoogaNeighbourhoodStamp))
                {
                    EvaluateWithBarriers(tiles, outputs, modifiers);
                }
                else
                {
                    foreach (int i in NextSweep(tiles.Count))
                    {
                        _evaluator.EvaluateTile(tiles[i], modifiers, outputs[i]);
                    }
                }
            }
            finally
            {
                _evaluator.EndPass();
                // Snapshot copies live only during an evaluation.
                _evaluator.ReleaseSnapshots();
            }
            if (averageSeams) _evaluator.AverageSeams(tiles, outputs);
            if (final) InvalidateBaseHeights(tiles);
        }

        #region Base heights
        // Heights of a tile without the ground rise stamps. They are evaluated when something reads them.
        private readonly Dictionary<UnityEngine.Terrain, StampMap> _baseHeights = new();
        private readonly HashSet<UnityEngine.Terrain> _validBaseHeights = new();
        // Base heights from an evaluation without all height stamps: some waited for their textures. After a script
        // reload, scripts set the stamp textures again in their first updates.
        private readonly HashSet<UnityEngine.Terrain> _provisionalBaseHeights = new();
        private readonly List<LoogaHeightModifier> _waitModifiers = new();
        // Most terrains in one pass of the base heights. Each has a float height texture during the pass.
        private const int BaseHeightBatch = 8;
        private readonly List<LoogaGroundRise> _rises = new();

        private readonly List<BaseHeightCheck> _baseHeightChecks = new();

        /// <summary>True while the comparison of new base heights with provisional ones runs.</summary>
        internal bool BaseHeightChecksOpen => _baseHeightChecks.Count > 0;

        /// <summary>Terrains whose provisional base heights were wrong and were updated. For tests.</summary>
        internal int CorrectedBaseHeights { get; private set; }

        private static RenderTexture FindBaseHeights(UnityEngine.Terrain terrain)
        {
            foreach (LoogaStampWorld world in Enabled)
            {
                if (Array.IndexOf(world.OwnedTerrains, terrain) >= 0) return world.GetBaseHeights(terrain);
            }
            return null;
        }

        private static bool AreBaseHeightsSettled()
        {
            foreach (LoogaStampWorld world in Enabled)
            {
                if (world.IsUpdating || world.HasRequestedUpdate || world._provisionalBaseHeights.Count > 0 ||
                    world.BaseHeightChecksOpen ||
                    world.HeightStampsWaitInUpdate()) return false;
            }
            return true;
        }

        /// <summary>
        /// The heights of a terrain of the world without the ground rise stamps, or null when no such stamp touches it.
        /// The texture stays valid until the heights of the terrain change.
        /// </summary>
        internal RenderTexture GetBaseHeights(UnityEngine.Terrain terrain)
        {
            if (Application.isPlaying || !terrain || !terrain.terrainData) return null;
            GetComponentsInChildren(false, _rises);
            if (!TouchesRise(terrain)) return null;
            RenderTexture heights = LoadValidBaseHeights(terrain);
            if (heights) return heights;
            EvaluateBaseHeights(FindMissingBaseHeights(terrain));
            return _baseHeights[terrain].Texture;
        }

        // The valid base heights of a terrain, from their file when they have no texture. Null when an evaluation must make
        // them.
        private RenderTexture LoadValidBaseHeights(UnityEngine.Terrain terrain)
        {
            return HasValidBaseHeights(terrain) ? _baseHeights[terrain].Load() : null;
        }

        // The terrain and the nearest terrains that also have no base heights. One pass evaluates a shared neighbour tile
        // one time. A pass for each terrain did that work again (Kubera World: 75 tiles for 20 terrains). Fill _rises first.
        private List<UnityEngine.Terrain> FindMissingBaseHeights(UnityEngine.Terrain terrain)
        {
            var missing = new List<UnityEngine.Terrain>();
            foreach (UnityEngine.Terrain other in OwnedTerrains)
            {
                if (other && other != terrain && other.terrainData && TouchesRise(other) && !HasValidBaseHeights(other))
                {
                    missing.Add(other);
                }
            }
            Vector2 center = new StampTile(terrain).WorldRect.center;
            missing.Sort((a, b) => Distance(a).CompareTo(Distance(b)));
            missing.Insert(0, terrain);
            if (missing.Count > BaseHeightBatch) missing.RemoveRange(BaseHeightBatch, missing.Count - BaseHeightBatch);
            return missing;

            float Distance(UnityEngine.Terrain other) => (new StampTile(other).WorldRect.center - center).sqrMagnitude;
        }

        // Fill _rises first.
        private bool TouchesRise(UnityEngine.Terrain terrain)
        {
            Rect rect = new StampTile(terrain).WorldRect;
            foreach (LoogaGroundRise rise in _rises)
            {
                if (rise.enabled && rise.Area.width > 0f && StampMapping.Touches(rect, rise.Area)) return true;
            }
            return false;
        }

        private bool HasValidBaseHeights(UnityEngine.Terrain terrain)
        {
            return _validBaseHeights.Contains(terrain) && _baseHeights.TryGetValue(terrain, out StampMap heights) &&
                heights.HasContent && heights.Width == new StampTile(terrain).Resolution;
        }

        // One pass for all terrains of the list: they share the areas of the stamps and the borders of smooth stamps.
        private void EvaluateBaseHeights(List<UnityEngine.Terrain> terrains)
        {
            var tiles = new List<StampTile>();
            var outputs = new RenderTexture[terrains.Count];
            for (int i = 0; i < terrains.Count; i++)
            {
                var tile = new StampTile(terrains[i]);
                if (_baseHeights.TryGetValue(terrains[i], out StampMap heights) && heights.Texture &&
                    heights.Width == tile.Resolution)
                {
                    heights.MarkChanged();
                }
                else
                {
                    heights?.Dispose();
                    heights = new StampMap(HeightStampEvaluator.CreateOutput(tile), false);
                    _baseHeights[terrains[i]] = heights;
                }
                tiles.Add(tile);
                outputs[i] = heights.Texture;
            }
            var modifiers = new List<LoogaHeightModifier>();
            GetHeightModifiers(modifiers);
            modifiers.RemoveAll(modifier => modifier is LoogaGroundRise);
            RenderTexture previous = RenderTexture.active;
            try
            {
                // The seams of one tile would take the raised borders of the stored neighbours. Each tile keeps its own.
                Evaluate(tiles, outputs, modifiers, false);
            }
            finally
            {
                RenderTexture.active = previous;
            }
            bool provisional = HeightStampsWait();
            foreach (UnityEngine.Terrain terrain in terrains)
            {
                _validBaseHeights.Add(terrain);
                if (provisional)
                {
                    _provisionalBaseHeights.Add(terrain);
                }
                else
                {
                    _provisionalBaseHeights.Remove(terrain);
                }
            }
        }

        // Many generated objects ask in the same editor update, and the check reads all stamps. The answer stays for the
        // update until a stamp changes. A loop that waits inside one update gets a new answer after the longest time.
        private bool HeightStampsWaitInUpdate()
        {
#if UNITY_EDITOR
            const double longest = 0.1;
            double now = UnityEditor.EditorApplication.timeSinceStartup;
            var key = (_editorUpdates, RevisionChanges);
            if (key != _waitKey || now - _waitTime > longest)
            {
                _waits = HeightStampsWait();
                _waitKey = key;
                _waitTime = now;
            }
            return _waits;
#else
            return HeightStampsWait();
#endif
        }

#if UNITY_EDITOR
        // Starts at 1, so the key of a new world is out of date.
        private static int _editorUpdates = 1;
        [NonSerialized] private (int Update, int Revision) _waitKey;
        [NonSerialized] private double _waitTime;
        [NonSerialized] private bool _waits;

        [UnityEditor.InitializeOnLoadMethod]
        private static void CountEditorUpdates()
        {
            UnityEditor.EditorApplication.update += () => _editorUpdates++;
        }
#endif

        // The base heights are without the ground rise stamps, so they do not wait for them.
        private bool HeightStampsWait()
        {
            GetComponentsInChildren(false, _waitModifiers);
            foreach (LoogaHeightModifier modifier in _waitModifiers)
            {
                if (modifier.enabled && modifier is not LoogaGroundRise &&
                    (!modifier.IsReady || LoogaStampTextureSource.Waits(modifier))) return true;
            }
            return false;
        }

        /// <summary>
        /// Evaluates the provisional base heights of some terrains again when no height stamp waits. Different heights
        /// update the terrain, because its textures and placements used the provisional ones. A later call compares them.
        /// </summary>
        internal void StepBaseHeights()
        {
            if (Application.isPlaying || IsUpdating) return;
            if (_baseHeightChecks.Count > 0)
            {
                foreach (BaseHeightCheck check in _baseHeightChecks)
                {
                    if (!check.IsDone) return;
                }
                FinishBaseHeightChecks();
            }
            if (_provisionalBaseHeights.Count == 0 || HeightStampsWait()) return;
            var provisional = new List<UnityEngine.Terrain>();
            foreach (UnityEngine.Terrain terrain in _provisionalBaseHeights)
            {
                provisional.Add(terrain);
                if (provisional.Count == BaseHeightBatch) break;
            }
            GetComponentsInChildren(false, _rises);
            var terrains = new List<UnityEngine.Terrain>();
            var olds = new List<RenderTexture>();
            foreach (UnityEngine.Terrain terrain in provisional)
            {
                _provisionalBaseHeights.Remove(terrain);
                if (!terrain || !terrain.terrainData || !_validBaseHeights.Remove(terrain) ||
                    !_baseHeights.Remove(terrain, out StampMap old)) continue;
                terrains.Add(terrain);
                // Null when the file is not readable. The check then updates the terrain.
                old.Load();
                olds.Add(old.Detach());
            }
            List<UnityEngine.Terrain> raised = terrains.FindAll(TouchesRise);
            if (raised.Count > 0) EvaluateBaseHeights(raised);

            for (int i = 0; i < terrains.Count; i++)
            {
                _baseHeights.TryGetValue(terrains[i], out StampMap heights);
                _baseHeightChecks.Add(new BaseHeightCheck(terrains[i], olds[i], heights?.Texture));
            }
        }

        // Updates the terrains whose new base heights differ from the provisional ones.
        private void FinishBaseHeightChecks()
        {
            var checks = new List<BaseHeightCheck>(_baseHeightChecks);
            _baseHeightChecks.Clear();
            foreach (BaseHeightCheck check in checks)
            {
                bool same = check.IsSame();
                check.Dispose();
                if (same || !check.Terrain || !check.Terrain.terrainData) continue;

                CorrectedBaseHeights++;
                Rect area = new StampTile(check.Terrain).WorldRect;
                _fieldMaps?.InvalidateFlow(area);
                RequestUpdate(area);
            }
        }

        // Compares the provisional base heights of a terrain with the new ones. The GPU needs about 0.2 s for each terrain, so
        // the editor continues until the readbacks end. The heights go to own arrays, because the data of a readback is valid
        // for one frame only.
        private sealed class BaseHeightCheck : IDisposable
        {
            public readonly UnityEngine.Terrain Terrain;
            private readonly RenderTexture _old;
            private readonly bool _comparable;
            private NativeArray<byte> _before;
            private NativeArray<byte> _after;
            private AsyncGPUReadbackRequest _beforeRequest;
            private AsyncGPUReadbackRequest _afterRequest;
            private int _open;
            private bool _failed;

            /// <param name="old">The provisional heights, or null. The check releases them.</param>
            /// <param name="heights">The new heights, or null when no ground rise touches the terrain now.</param>
            public BaseHeightCheck(UnityEngine.Terrain terrain, RenderTexture old, RenderTexture heights)
            {
                Terrain = terrain;
                _old = old;
                _comparable = old && heights && heights.width == old.width && heights.height == old.height &&
                    heights.graphicsFormat == old.graphicsFormat;
                if (!_comparable) return;

                int bytes = old.width * old.height * (int)GraphicsFormatUtility.GetBlockSize(old.graphicsFormat);
                _before = new NativeArray<byte>(bytes, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                _after = new NativeArray<byte>(bytes, Allocator.Persistent, NativeArrayOptions.UninitializedMemory);
                _open = 2;
                _beforeRequest = AsyncGPUReadback.RequestIntoNativeArray(ref _before, old, 0, OnRead);
                _afterRequest = AsyncGPUReadback.RequestIntoNativeArray(ref _after, heights, 0, OnRead);
            }

            public bool IsDone => _open == 0;

            private void OnRead(AsyncGPUReadbackRequest request)
            {
                _open--;
                _failed |= request.hasError;
            }

            public bool IsSame()
            {
                Wait();
                return _comparable && !_failed && _before.ArraysEqual(_after);
            }

            private void Wait()
            {
                if (IsDone) return;
                // The callbacks run in WaitForCompletion.
                _beforeRequest.WaitForCompletion();
                _afterRequest.WaitForCompletion();
            }

            public void Dispose()
            {
                // A readback writes into its array until it ends.
                Wait();
                if (_before.IsCreated) _before.Dispose();
                if (_after.IsCreated) _after.Dispose();
                if (!_old) return;
                _old.Release();
                DestroyImmediate(_old);
            }
        }

        /// <summary>
        /// The heights of a terrain without the ground rise stamps, or null when no such stamp touches it. A mask that
        /// stamps read must use them: placements raise the ground, so a mask from the terrain heights never settles.
        /// Read them at once. They are valid until the heights change.
        /// </summary>
        public StampHeights ReadBaseHeights(UnityEngine.Terrain terrain)
        {
            RenderTexture heights = GetBaseHeights(terrain);
            return heights ? new StampHeights(new[] { terrain }, new[] { heights }, false) : null;
        }

        private void PrepareBaseHeights(IReadOnlyList<StampTile> tiles)
        {
            GetComponentsInChildren(false, _rises);
            if (tiles == null || _rises.Count == 0) return;
            var terrains = new HashSet<UnityEngine.Terrain>();
            foreach (StampTile tile in tiles)
            {
                UnityEngine.Terrain terrain = tile.Terrain;
                UnityEngine.Terrain left = terrain.leftNeighbor, right = terrain.rightNeighbor;
                AddColumn(terrains, terrain);
                AddColumn(terrains, left);
                AddColumn(terrains, right);
            }
            if (Application.isPlaying) return;
            var batch = new List<UnityEngine.Terrain>();
            foreach (UnityEngine.Terrain terrain in OwnedTerrains)
            {
                if (!terrain || !terrain.terrainData || !terrains.Contains(terrain) || !TouchesRise(terrain) ||
                    LoadValidBaseHeights(terrain)) continue;
                batch.Add(terrain);
                if (batch.Count < BaseHeightBatch) continue;
                EvaluateBaseHeights(batch);
                batch.Clear();
            }
            if (batch.Count > 0) EvaluateBaseHeights(batch);
        }

        private static void AddColumn(HashSet<UnityEngine.Terrain> terrains, UnityEngine.Terrain terrain)
        {
            if (!terrain) return;
            terrains.Add(terrain);
            if (terrain.topNeighbor) terrains.Add(terrain.topNeighbor);
            if (terrain.bottomNeighbor) terrains.Add(terrain.bottomNeighbor);
        }

        private void InvalidateBaseHeights(List<StampTile> tiles)
        {
            GetComponentsInChildren(false, _rises);
            foreach (StampTile tile in tiles)
            {
                _validBaseHeights.Remove(tile.Terrain);
#if UNITY_EDITOR
                foreach (LoogaGroundRise rise in _rises)
                {
                    if (rise.enabled && StampMapping.Touches(tile.WorldRect, rise.Area)) rise.NoteMissed(tile.WorldRect);
                }
#endif
            }
        }

        private void ReleaseBaseHeights()
        {
            foreach (BaseHeightCheck check in _baseHeightChecks) check.Dispose();
            _baseHeightChecks.Clear();
            foreach (StampMap heights in _baseHeights.Values) heights.Dispose();
            _baseHeights.Clear();
            _validBaseHeights.Clear();
            _provisionalBaseHeights.Clear();
        }

        /// <summary>The rise of the ground at a world XZ point, in metres.</summary>
        private float GroundRiseAt(float x, float z)
        {
            float rise = 0f;
#if UNITY_EDITOR
            foreach (LoogaGroundRise stamp in _rises)
            {
                if (stamp && stamp.isActiveAndEnabled) rise = Mathf.Max(rise, stamp.RiseAt(x, z));
            }
#endif
            return rise;
        }

        /// <summary>Radius of a prefab in prefab units: of its whole width (x) and of its base (y).</summary>
        internal Vector2 PrefabRadii(GameObject prefab)
        {
            _placementFieldMaps ??= new PlacementFieldMaps();
            return _placementFieldMaps.Radii(prefab);
        }

        /// <summary>Writes the stored placements again, for example after the ground under them rose.</summary>
        internal void RewritePlacements()
        {
            if (StoredPlacements != null) WritePlacements(StoredPlacements);
        }

        /// <summary>
        /// Writes the stored placements in a region again after the ground under them rose there. The entries of the other
        /// stamps stay.
        /// </summary>
        /// <param name="riseBefore">The <see cref="RiseVersion"/> before the change.</param>
        internal void RewritePlacements(Rect region, int riseBefore)
        {
            if (StoredPlacements == null) return;
            if (_writtenRise != riseBefore)
            {
                WritePlacements(StoredPlacements);
                return;
            }
            foreach (LoogaObjectStamp stamp in StoredPlacements.Stamps)
            {
                if (stamp && StoredPlacements.HasPlacementIn(stamp, region)) _writtenPlacements.Remove(stamp);
            }
            _writtenRise = RiseVersion();
            WritePlacements(StoredPlacements);
        }

        /// <summary>A number that changes when the ground rise of any stamp changes.</summary>
        internal int RiseVersion()
        {
            var version = new HashCode();
#if UNITY_EDITOR
            GetComponentsInChildren(false, _rises);
            foreach (LoogaGroundRise rise in _rises)
            {
                if (!rise.isActiveAndEnabled || !rise.IsReady) continue;
                version.Add(RuntimeHelpers.GetHashCode(rise));
                version.Add(rise.MapVersion);
            }
#endif
            return version.ToHashCode();
        }
        #endregion

        // A neighbourhood stamp reads the heights of the neighbour tiles, so it splits the stack into segments. After a
        // segment, a tile stores the border ring of its state. The stamp of a tile then reads its own state and the rings
        // of its neighbours. A neighbour that is not written and has a stored ring needs no evaluation. Other neighbours
        // run only the segments that their neighbours need.
        private void EvaluateWithBarriers(List<StampTile> tiles, RenderTexture[] outputs,
            List<LoogaHeightModifier> modifiers)
        {
            // A stamp with more than one pass is in the list one time for each pass.
            var barriers = new List<LoogaNeighbourhoodStamp>();
            var passes = new List<int>();
            var segments = new List<List<LoogaHeightModifier>> { new() };
            foreach (LoogaHeightModifier modifier in modifiers)
            {
                if (modifier is LoogaNeighbourhoodStamp barrier)
                {
                    for (int pass = 0; pass < barrier.Passes; pass++)
                    {
                        barriers.Add(barrier);
                        passes.Add(pass);
                        segments.Add(new List<LoogaHeightModifier>());
                    }
                }
                else
                {
                    segments[^1].Add(modifier);
                }
            }

            _evaluator.ReleaseDeadNeighbourhoodRings();
            var all = new Dictionary<UnityEngine.Terrain, StampTile>();
            foreach (StampTile tile in GetTiles(null))
            {
                all[tile.Terrain] = tile;
            }
            // Needed tiles of each segment, from the last segment back. Segment k + 1 needs the rings of the
            // neighbours within the reach of barrier k.
            var needed = new HashSet<UnityEngine.Terrain>[segments.Count];
            needed[^1] = new HashSet<UnityEngine.Terrain>(tiles.ConvertAll(tile => tile.Terrain));
            var neighbours = new UnityEngine.Terrain[9];
            for (int k = barriers.Count - 1; k >= 0; k--)
            {
                needed[k] = new HashSet<UnityEngine.Terrain>(needed[k + 1]);
                if (!barriers[k].ReadsNeighbours) continue;
                Rect cull = _evaluator.AreaOf(barriers[k]);
                foreach (UnityEngine.Terrain terrain in needed[k + 1])
                {
                    Rect tileRect = all[terrain].WorldRect;
                    if (!StampMapping.Touches(tileRect, cull)) continue;
                    Rect read = Grow(StampMapping.Intersect(tileRect, cull), barriers[k].Reach);
                    GetNeighbours(terrain, all, neighbours);
                    foreach (UnityEngine.Terrain neighbour in neighbours)
                    {
                        if (!neighbour || needed[k].Contains(neighbour)) continue;
                        if (!StampMapping.Touches(all[neighbour].WorldRect, read)) continue;
                        if (_evaluator.HasNeighbourhoodRing(all[neighbour], barriers[k], passes[k])) continue;
                        needed[k].Add(neighbour);
                    }
                }
            }

            // The modifiers after each segment. A snapshot limit there can read a snapshot of an earlier segment.
            var laterModifiers = new List<LoogaHeightModifier>[segments.Count];
            laterModifiers[^1] = new List<LoogaHeightModifier>();
            for (int k = segments.Count - 2; k >= 0; k--)
            {
                laterModifiers[k] = new List<LoogaHeightModifier>(segments[k + 1]);
                laterModifiers[k].AddRange(laterModifiers[k + 1]);
            }

            var written = new Dictionary<UnityEngine.Terrain, RenderTexture>();
            for (int i = 0; i < tiles.Count; i++)
            {
                written[tiles[i].Terrain] = outputs[i];
            }
            using var states = new HeightStatePool();
            // The number of segments that each tile has run.
            var progress = new Dictionary<UnityEngine.Terrain, int>();
            foreach (int i in NextSweep(tiles.Count))
            {
                RunSegments(tiles[i].Terrain, segments.Count - 1);
            }
            PeakHeightStates = states.Peak;

            // Runs the segments of a tile up to a segment and stores its ring there. Before the tile applies a
            // neighbourhood stamp, the neighbours that it reads run up to that stamp. So a tile finishes early and gives
            // its state back, and only the tiles around the current one hold a state (16 MB for a tile of 2049).
            void RunSegments(UnityEngine.Terrain terrain, int last)
            {
                StampTile tile = all[terrain];
                progress.TryGetValue(terrain, out int k);
                for (; k <= last; k++)
                {
                    if (k > 0)
                    {
                        ApplyBarrier(tile, k - 1);
                    }
                    RenderTexture state = states.Get(tile);
                    _evaluator.EvaluateSegment(tile, segments[k], laterModifiers[k], state, k == 0);
                    progress[terrain] = k + 1;
                    bool ends = k == segments.Count - 1;
                    if (!ends && barriers[k].ReadsNeighbours &&
                        StampMapping.Touches(tile.WorldRect, Grow(_evaluator.AreaOf(barriers[k]), barriers[k].Reach)))
                    {
                        _evaluator.StoreNeighbourhoodRing(tile, barriers[k], passes[k], state);
                    }
                    if (ends)
                    {
                        _evaluator.WriteState(tile, state, written[terrain]);
                    }
                    if (ends || !needed[k + 1].Contains(terrain))
                    {
                        states.Return(terrain);
                    }
                }
            }

            void ApplyBarrier(in StampTile tile, int k)
            {
                LoogaNeighbourhoodStamp barrier = barriers[k];
                Rect cull = _evaluator.AreaOf(barrier);
                if (!StampMapping.Touches(tile.WorldRect, cull)) return;
                var around = new UnityEngine.Terrain[9];
                GetNeighbours(tile.Terrain, all, around);
                if (barrier.ReadsNeighbours)
                {
                    Rect read = Grow(StampMapping.Intersect(tile.WorldRect, cull), barrier.Reach);
                    foreach (UnityEngine.Terrain neighbour in around)
                    {
                        if (!neighbour || neighbour == tile.Terrain || !needed[k].Contains(neighbour)) continue;
                        if (StampMapping.Touches(all[neighbour].WorldRect, read)) RunSegments(neighbour, k);
                    }
                }
                _evaluator.ApplyNeighbourhood(tile, barrier, passes[k], states.Get(tile), around);
            }
        }

        /// <summary>
        /// The most height states that one evaluation with neighbourhood stamps held at a time. Memory checks read it.
        /// </summary>
        internal static int PeakHeightStates { get; private set; }

        // The evaluation states of the tiles that have started and not finished. A finished tile gives its texture to the
        // next tile of the same size.
        private sealed class HeightStatePool : IDisposable
        {
            private readonly Dictionary<UnityEngine.Terrain, RenderTexture> _used = new();
            private readonly List<RenderTexture> _free = new();

            internal int Peak { get; private set; }

            internal RenderTexture Get(in StampTile tile)
            {
                if (_used.TryGetValue(tile.Terrain, out RenderTexture state)) return state;
                int size = tile.Resolution;
                int index = _free.FindIndex(free => free.width == size);
                if (index >= 0)
                {
                    state = _free[index];
                    _free.RemoveAt(index);
                }
                else
                {
                    // A state of another size is of no use now, and it would only hold memory.
                    ReleaseFree();
                    state = HeightStampEvaluator.CreateState(tile);
                }
                _used.Add(tile.Terrain, state);
                Peak = Mathf.Max(Peak, _used.Count);
                return state;
            }

            internal void Return(UnityEngine.Terrain terrain)
            {
                if (_used.Remove(terrain, out RenderTexture state)) _free.Add(state);
            }

            public void Dispose()
            {
                _free.AddRange(_used.Values);
                _used.Clear();
                ReleaseFree();
            }

            private void ReleaseFree()
            {
                foreach (RenderTexture state in _free)
                {
                    state.Release();
                    DestroyImmediate(state);
                }
                _free.Clear();
            }
        }

        // The tile (slot 4) and its eight neighbours in the world: slot = (z offset + 1) * 3 + (x offset + 1).
        // A neighbour outside the world, or with another resolution, is null.
        private static void GetNeighbours(UnityEngine.Terrain terrain, Dictionary<UnityEngine.Terrain, StampTile> all,
            UnityEngine.Terrain[] neighbours)
        {
            UnityEngine.Terrain left = terrain.leftNeighbor, right = terrain.rightNeighbor;
            UnityEngine.Terrain bottom = terrain.bottomNeighbor, top = terrain.topNeighbor;
            neighbours[0] = left ? left.bottomNeighbor : bottom ? bottom.leftNeighbor : null;
            neighbours[1] = bottom;
            neighbours[2] = right ? right.bottomNeighbor : bottom ? bottom.rightNeighbor : null;
            neighbours[3] = left;
            neighbours[4] = terrain;
            neighbours[5] = right;
            neighbours[6] = left ? left.topNeighbor : top ? top.leftNeighbor : null;
            neighbours[7] = top;
            neighbours[8] = right ? right.topNeighbor : top ? top.rightNeighbor : null;
            int resolution = terrain.terrainData.heightmapResolution;
            for (int slot = 0; slot < 9; slot++)
            {
                UnityEngine.Terrain neighbour = neighbours[slot];
                if (neighbour && (!all.ContainsKey(neighbour) ||
                    neighbour.terrainData.heightmapResolution != resolution))
                {
                    neighbours[slot] = null;
                }
            }
        }

        /// <summary>
        /// Grows a height region by the reach of every enabled neighbourhood stamp (for example a smooth stamp) whose
        /// reach it touches, so the tiles whose stamps read the changed heights update too.
        /// </summary>
        public Rect GrowForSmoothing(Rect region)
        {
            var modifiers = new List<LoogaHeightModifier>();
            GetHeightModifiers(modifiers);
            float reach = 0f;
            foreach (LoogaHeightModifier modifier in modifiers)
            {
                if (modifier is not LoogaNeighbourhoodStamp stamp) continue;
                // Repeated Gaussian blurs reach as far as one blur with the root of their number times the sigma.
                float stampReach = stamp.Reach * Mathf.Sqrt(stamp.Passes);
                if (StampMapping.Touches(Grow(stamp.GetCullRect(), stampReach), region))
                {
                    reach = Mathf.Max(reach, stampReach);
                }
            }
            return reach > 0f ? Grow(region, reach) : region;
        }

        private static Rect Grow(Rect rect, float amount)
        {
            return Rect.MinMaxRect(rect.xMin - amount, rect.yMin - amount, rect.xMax + amount, rect.yMax + amount);
        }

        private RenderTexture GetOutput(in StampTile tile)
        {
            if (_outputs.TryGetValue(tile.Terrain, out RenderTexture output) && output &&
                output.width == tile.Resolution)
            {
                return output;
            }
            output = HeightStampEvaluator.CreateOutput(tile);
            _outputs[tile.Terrain] = output;
            return output;
        }

        // Terrains in the world order. A region keeps only the terrains whose rectangle touches it.
        private List<StampTile> GetTiles(Rect? region)
        {
            var tiles = new List<StampTile>(OwnedTerrains.Length);
            foreach (UnityEngine.Terrain terrain in OwnedTerrains)
            {
                if (!terrain || !terrain.terrainData) continue;
                var tile = new StampTile(terrain);
                if (region.HasValue && !StampMapping.Touches(tile.WorldRect, region.Value)) continue;
                tiles.Add(tile);
            }
            return tiles;
        }

        /// <summary>World XZ rectangle that contains all owned terrains.</summary>
        internal Rect WorldRect()
        {
            Rect? all = null;
            foreach (UnityEngine.Terrain terrain in OwnedTerrains)
            {
                if (!terrain || !terrain.terrainData) continue;
                Rect rect = new StampTile(terrain).WorldRect;
                all = all.HasValue ? Rect.MinMaxRect(Mathf.Min(all.Value.xMin, rect.xMin),
                    Mathf.Min(all.Value.yMin, rect.yMin), Mathf.Max(all.Value.xMax, rect.xMax),
                    Mathf.Max(all.Value.yMax, rect.yMax)) : rect;
            }
            return all ?? Rect.zero;
        }
        #endregion

        #region Textures
        /// <summary>Gets the active texture modifiers in hierarchy order.</summary>
        public void GetTextureModifiers(List<LoogaTextureModifier> modifiers)
        {
            UpgradeStampData();
            GetComponentsInChildren(false, modifiers);
            // A stamp that waits for the falloff texture of its texture source would paint its whole box.
            modifiers.RemoveAll(modifier => !modifier.enabled || LoogaStampTextureSource.Waits(modifier));
        }

        /// <summary>
        /// Gets the terrain layers that the texture modifiers use, also disabled ones, sorted by name. <see cref="SyncTerrainLayers"/>
        /// gives this list to the terrains.
        /// </summary>
        public List<TerrainLayer> GetTerrainLayers()
        {
            var layers = new List<TerrainLayer>();
            foreach (LoogaTextureModifier modifier in GetComponentsInChildren<LoogaTextureModifier>(true))
            {
                TerrainLayer layer = modifier.Layer;
                if (layer && !layers.Contains(layer))
                {
                    layers.Add(layer);
                }
            }
            layers.Sort((a, b) => Comparer<string>.Default.Compare(a.name, b.name));
            return layers;
        }

        /// <summary>
        /// Gives each owned terrain the layer list of <see cref="GetTerrainLayers"/> when its list differs.
        /// Rebuild the textures after a change.
        /// </summary>
        /// <returns>The number of terrains that changed.</returns>
        public int SyncTerrainLayers()
        {
            return SyncTerrainLayers(null);
        }

        // Adds the changed terrains to the list.
        private int SyncTerrainLayers(List<UnityEngine.Terrain> changedTerrains)
        {
            TerrainLayer[] layers = GetTerrainLayers().ToArray();
            int changed = 0;
            foreach (UnityEngine.Terrain terrain in OwnedTerrains)
            {
                if (!terrain || !terrain.terrainData) continue;
                TerrainLayer[] current = terrain.terrainData.terrainLayers;
                bool same = current.Length == layers.Length;
                for (int i = 0; same && i < layers.Length; i++)
                {
                    same = current[i] == layers[i];
                }
                if (same) continue;
                terrain.terrainData.terrainLayers = layers;
                // The renderer binds the control textures and layer data again.
                if (LoogaTerrainTile.TryGet(terrain, out TerrainRenderer renderer))
                {
                    renderer.RefreshSource();
                }
                changedTerrains?.Add(terrain);
                changed++;
            }
            // Terrains that draw with a Looga terrain surface need the same layer list in the surface.
            if (changed > 0)
            {
                LoogaTerrainSurfaceBinding.SyncSurfaceLayers(OwnedTerrains);
            }
            return changed;
        }

        /// <summary>
        /// Evaluates all texture modifiers into new alphamap textures, one set for each terrain. The terrains do not
        /// change. Layer channels follow the current layer list of each terrain.
        /// </summary>
        /// <returns>The alphamaps. The caller must dispose them.</returns>
        public StampAlphamaps EvaluateTextures()
        {
            return EvaluateTextures(null);
        }

        /// <param name="include">Keeps only the modifiers that it accepts. Null keeps all.</param>
        internal StampAlphamaps EvaluateTextures(Predicate<LoogaTextureModifier> include)
        {
            List<TextureStampEvaluator.TileLayers> layers = EvaluateTextureLayers(include);
            var alphamaps = new RenderTexture[layers.Count][];
            try
            {
                for (int i = 0; i < layers.Count; i++)
                {
                    alphamaps[i] = _textureEvaluator.WriteAlphamaps(layers[i]);
                }
            }
            finally
            {
                foreach (TextureStampEvaluator.TileLayers tile in layers)
                {
                    tile.Dispose();
                }
            }
            return new StampAlphamaps(layers.ConvertAll(tile => tile.Terrain).ToArray(), alphamaps);
        }

        /// <summary>
        /// Layer and weight maps of every terrain after all texture passes and the edge copy, in terrain order. The
        /// caller disposes each tile. <see cref="WriteAlphamaps"/> converts one tile.
        /// </summary>
        internal List<TextureStampEvaluator.TileLayers> EvaluateTextureLayers(Predicate<LoogaTextureModifier> include)
        {
            return EvaluateTextureLayers(GetTiles(null), include, null);
        }

        // Evaluates the tiles. With stored maps, the borders against terrains that are not in the list keep their stored
        // texels.
        private List<TextureStampEvaluator.TileLayers> EvaluateTextureLayers(List<StampTile> tiles,
            Predicate<LoogaTextureModifier> include,
            IReadOnlyDictionary<UnityEngine.Terrain, TextureStampEvaluator.TileLayers> stored)
        {
            using StampSections.Scope section = StampSections.Measure(StampSection.TextureEvaluation);
            CreateTextureEvaluator();
            var modifiers = new List<LoogaTextureModifier>();
            GetTextureModifiers(modifiers);
            if (include != null)
            {
                modifiers.RemoveAll(modifier => !include(modifier));
            }
            HeightSampling heights = CreateHeightSampling(tiles);
            var layers = new List<TextureStampEvaluator.TileLayers>(new TextureStampEvaluator.TileLayers[tiles.Count]);
            PlacementFieldSources fieldSources = null;
            try
            {
                _fieldMaps.PrepareFlow(tiles.FindAll(tile => TextureStampEvaluator.ReadsFlow(tile, modifiers)),
                    heights.Get);
                foreach (int i in NextSweep(tiles.Count))
                {
                    Texture placementFields = StoredPlacementFields(tiles[i], modifiers, ref fieldSources);
                    layers[i] = _textureEvaluator.EvaluateTile(tiles[i], modifiers, heights.Get, _fieldMaps,
                        placementFields);
                    if (!placementFields)
                    {
                        layers[i].KeepRawBorders();
                    }
                }
                _textureEvaluator.CopyEdges(layers);
                if (stored != null)
                {
                    TextureStampEvaluator.KeepStoredBorders(layers, stored);
                }
            }
            catch
            {
                foreach (TextureStampEvaluator.TileLayers tile in layers)
                {
                    tile?.Dispose();
                }
                throw;
            }
            finally
            {
                _fieldMaps.Release();
                heights.Dispose();
            }
            return layers;
        }

        // The placement field map of a tile from the stored placements, when a texture stamp on the tile reads it. Null
        // otherwise, and before the first placement write: the texture evaluation then skips these stamps until the
        // placement write updates their textures (RefreshPlacementFieldTextures).
        private Texture StoredPlacementFields(in StampTile tile, List<LoogaTextureModifier> modifiers,
            ref PlacementFieldSources sources)
        {
            if (!HasStoredPlacements) return null;
            bool needed = false;
            foreach (LoogaTextureModifier modifier in modifiers)
            {
                needed |= modifier is LoogaTextureStamp { ReadsPlacementFields: true } &&
                    modifier.Touches(tile.WorldRect);
            }
            if (!needed) return null;
            sources ??= CreateFieldSources(new List<StampTile>());
            _placementFieldMaps ??= new PlacementFieldMaps();
            Texture fields = _placementFieldMaps.Build(tile, sources, OwnedTerrains);
            NoteRefusedReads(tile.WorldRect);
            return fields;
        }

        private void SetFieldBudgets()
        {
            _evaluator.DistanceFields.CacheBudget = (long)DistanceFieldBudget * 1024 * 1024;
            _evaluator.WaterFields.CacheBudget = (long)WaterFieldBudget * 1024 * 1024;
        }

        private void CreateTextureEvaluator()
        {
            _evaluator ??= new HeightStampEvaluator();
            SetFieldBudgets();
            _textureEvaluator ??= new TextureStampEvaluator(_evaluator.DistanceFields, _evaluator.WaterFields);
            _fieldMaps ??= new TerrainFieldMaps();
        }

        // Height sampling for the terrains of the world.
        // The heights of the tiles and their neighbours are ready before the evaluation, because a height evaluation changes
        // the shared buffers of a running texture or placement evaluation.
        private HeightSampling CreateHeightSampling(IReadOnlyList<StampTile> tiles)
        {
            PrepareBaseHeights(tiles);
            var world = new HashSet<UnityEngine.Terrain>();
            foreach (UnityEngine.Terrain terrain in OwnedTerrains)
            {
                if (terrain && terrain.terrainData) world.Add(terrain);
            }
            return new HeightSampling(this, world);
        }

        /// <summary>
        /// Gives the texture filters the terrain heights with anisoLevel 0 for the time of one evaluation. The terrain heightmap textures have anisoLevel 1, and forced anisotropic
        /// filtering changes the samples, also with explicit levels and inline samplers. Restores the levels on
        /// dispose.
        /// </summary>
        private sealed class HeightSampling : IDisposable
        {
            private readonly LoogaStampWorld _owner;
            private readonly HashSet<UnityEngine.Terrain> _world;
            private readonly Dictionary<RenderTexture, int> _levels = new();

            internal HeightSampling(LoogaStampWorld owner, HashSet<UnityEngine.Terrain> world)
            {
                _owner = owner;
                _world = world;
            }

            /// <summary>The heights of a terrain of the world, or null.</summary>
            internal RenderTexture Get(UnityEngine.Terrain terrain)
            {
                if (!terrain || !_world.Contains(terrain)) return null;
                // Textures and placements do not read the ground that rises around them.
                RenderTexture heights = _owner.GetBaseHeights(terrain);
                if (!heights) heights = terrain.terrainData.heightmapTexture;
                if (!_levels.ContainsKey(heights))
                {
                    _levels[heights] = heights.anisoLevel;
                    heights.anisoLevel = 0;
                }
                return heights;
            }

            public void Dispose()
            {
                foreach (KeyValuePair<RenderTexture, int> pair in _levels)
                {
                    if (pair.Key)
                    {
                        pair.Key.anisoLevel = pair.Value;
                    }
                }
                _levels.Clear();
            }
        }

        /// <summary>Alphamaps of one evaluated tile. Release them with RenderTexture.ReleaseTemporary.</summary>
        internal RenderTexture[] WriteAlphamaps(TextureStampEvaluator.TileLayers tile)
        {
            return _textureEvaluator.WriteAlphamaps(tile);
        }

        /// <summary>
        /// Evaluates all texture modifiers and writes the alphamaps into the terrains on the GPU. The CPU copies of the
        /// alphamaps synchronize later (on save or on request). The world keeps the layer and weight
        /// maps of each terrain for region updates.
        /// </summary>
        public void RebuildTextures()
        {
            _texturesRebuiltSinceLoad = true;
            // Heights can change outside the stamp world, for example by an undo, so a full rebuild measures the flow
            // again.
            _fieldMaps?.ClearFlow();
            ReleaseTextureLayers();
            SyncTerrainLayers();
            WriteTextures(EvaluateTextureLayers(GetTiles(null), null, null), WorldRect());
        }

        /// <summary>
        /// Evaluates the textures of the terrains near a world XZ rectangle and writes them on the GPU. The rectangle
        /// grows by two alphamap texels, so a change next to a tile edge also updates the neighbor. Edges and corners
        /// against other terrains keep their stored texels. Without stored maps of a terrain that the region does not
        /// cover, or after a change of its layer list, all terrains are rebuilt.
        /// </summary>
        /// <returns>The number of terrains written.</returns>
        public int UpdateTextureRegion(Rect worldRegion)
        {
            var relayered = new List<UnityEngine.Terrain>();
            SyncTerrainLayers(relayered);
            Rect region = GrowByTexels(worldRegion);
            if (relayered.Exists(terrain => !Covers(region, terrain)) || !HasTextureLayers(region))
            {
                RebuildTextures();
                return _textureLayers.Count;
            }
            // Their stored maps count the layers of the old list.
            relayered.ForEach(ForgetTextureLayers);
            List<StampTile> tiles = GetTiles(region);
            if (tiles.Count == 0) return 0;
            if (!LoadTextureLayers(tiles, region))
            {
                RebuildTextures();
                return _textureLayers.Count;
            }
            WriteTextures(EvaluateTextureLayers(tiles, null, _textureLayers), region);
            return tiles.Count;
        }

        /// <summary>
        /// Measures the water flow that <see cref="UpdateTextureRegion"/> needs without a wait for the GPU or the flow jobs.
        /// Call it in each editor tick until it returns true, then update the region.
        /// </summary>
        public bool PrepareTextureRegion(Rect worldRegion)
        {
            CreateTextureEvaluator();
            if (!_fieldMaps.StepFlow()) return false;
            var modifiers = new List<LoogaTextureModifier>();
            GetTextureModifiers(modifiers);
            List<StampTile> tiles = GetTiles(GrowByTexels(worldRegion))
                .FindAll(tile => TextureStampEvaluator.ReadsFlow(tile, modifiers));
            if (tiles.Count == 0) return true;
            using HeightSampling heights = CreateHeightSampling(tiles);
            return _fieldMaps.StartFlow(tiles, heights.Get);
        }

        // The region with a border of two texels of the widest control map.
        private Rect GrowByTexels(Rect worldRegion)
        {
            float margin = 0f;
            foreach (UnityEngine.Terrain terrain in OwnedTerrains)
            {
                if (!terrain || !terrain.terrainData) continue;
                margin = Mathf.Max(margin,
                    2f * terrain.terrainData.size.x / TextureStampEvaluator.ControlResolution(terrain));
            }
            return Rect.MinMaxRect(worldRegion.xMin - margin, worldRegion.yMin - margin, worldRegion.xMax + margin,
                worldRegion.yMax + margin);
        }

        /// <summary>
        /// True when a texture modifier that reads heights (slope or height filter) covers a terrain that the world XZ
        /// rectangle touches. Height changes there must update the textures too.
        /// </summary>
        public bool TexturesReadHeights(Rect worldRegion)
        {
            var modifiers = new List<LoogaTextureModifier>();
            GetTextureModifiers(modifiers);
            List<StampTile> tiles = GetTiles(worldRegion);
            foreach (LoogaTextureModifier modifier in modifiers)
            {
                if (modifier is not LoogaTextureStamp { NeedsHeights: true }) continue;
                foreach (StampTile tile in tiles)
                {
                    if (modifier.Touches(tile.WorldRect)) return true;
                }
            }
            return false;
        }

        /// <summary>
        /// Distance in metres around a height change in which an edit updates the textures and placements of the field
        /// filters. It is 0 when no texture, detail or object stamp uses a field filter. Flow fields can change farther
        /// downstream: those changes show after a full texture or placement update.
        /// </summary>
        public float TerrainFieldReach
        {
            get
            {
                float reach = 0f;
                var textures = new List<LoogaTextureModifier>();
                GetTextureModifiers(textures);
                foreach (LoogaTextureModifier modifier in textures)
                {
                    if (modifier is LoogaTextureStamp stamp)
                    {
                        reach = Mathf.Max(reach, TerrainFieldMaps.ReachOf(stamp.FieldFilter, stamp.FieldFilter2));
                    }
                }
                var placements = new List<LoogaPlacementModifier>();
                GetPlacementModifiers(placements);
                foreach (LoogaPlacementModifier modifier in placements)
                {
                    reach = Mathf.Max(reach, TerrainFieldReachOf(modifier));
                }
                return Mathf.Min(reach, FlowUpdateMargin);
            }
        }

        // Largest growth of an edit update for the field filters, in metres. The full flow reach would update about
        // 2 km wide areas for each edit.
        private const float FlowUpdateMargin = 128f;

        /// <summary>
        /// The flow map of one terrain of the world: R = log10 upstream area (square metres), G = wetness index. The
        /// world keeps the map in its cache. The caller must not destroy it. Null for other terrains.
        /// </summary>
        public Texture2D MeasureTerrainFlow(UnityEngine.Terrain terrain)
        {
            if (!terrain || !terrain.terrainData || Array.IndexOf(OwnedTerrains, terrain) < 0) return null;
            CreateTextureEvaluator();
            using HeightSampling heights = CreateHeightSampling(new[] { new StampTile(terrain) });
            Texture2D flow = _fieldMaps.Get(new StampTile(terrain), heights.Get, true)?.Water;
            _fieldMaps.Release();
            return flow;
        }

        /// <summary>
        /// Measures the terrain fields of one terrain of the world from its current heights, for debug views and
        /// tests. See <see cref="TerrainField"/> for the channels. The caller releases both maps with
        /// RenderTexture.ReleaseTemporary.
        /// </summary>
        /// <param name="shape">R steepness, G relative height 4 m, B relative height 20 m, A northness.</param>
        /// <param name="faces">R face above distance, G face above angle, B face below distance, A face below drop.</param>
        /// <returns>False when the terrain is not a terrain of the world.</returns>
        public bool MeasureTerrainFields(UnityEngine.Terrain terrain, out RenderTexture shape, out RenderTexture faces)
        {
            shape = null;
            faces = null;
            if (!terrain || !terrain.terrainData || Array.IndexOf(OwnedTerrains, terrain) < 0) return false;
            CreateTextureEvaluator();
            using HeightSampling heights = CreateHeightSampling(new[] { new StampTile(terrain) });
            TerrainFieldMaps.TileFields fields = _fieldMaps.Measure(new StampTile(terrain), heights.Get);
            if (fields == null) return false;
            shape = fields.Shape;
            faces = fields.Faces;
            return true;
        }

        /// <summary>
        /// Builds the placement field map of one terrain of the world from the stored placements, for debug views and
        /// tests: R = canopy, G = object foot distance in metres. The world keeps the map until the next build, so the
        /// caller must not destroy it. Null for other terrains and before the first placement write.
        /// </summary>
        public Texture2D MeasurePlacementFields(UnityEngine.Terrain terrain)
        {
            if (!terrain || !terrain.terrainData || Array.IndexOf(OwnedTerrains, terrain) < 0 || !HasStoredPlacements)
            {
                return null;
            }
            _placementFieldMaps ??= new PlacementFieldMaps();
            var tile = new StampTile(terrain);
            Texture2D fields = _placementFieldMaps.Build(tile, CreateFieldSources(new List<StampTile>()), OwnedTerrains);
            NoteRefusedReads(tile.WorldRect);
            return fields;
        }

        // Takes a refused prefab mesh vertex read of the last evaluation (PlacementFieldMaps.TryReadVertices) and
        // keeps the area for an update after RefusedReadDelay.
        private void NoteRefusedReads(Rect area)
        {
            if (!PlacementFieldMaps.TakeRefusedRead()) return;
            Rect? last = _refusedReadArea;
            _refusedReadArea = last.HasValue ? Rect.MinMaxRect(Mathf.Min(last.Value.xMin, area.xMin),
                Mathf.Min(last.Value.yMin, area.yMin), Mathf.Max(last.Value.xMax, area.xMax),
                Mathf.Max(last.Value.yMax, area.yMax)) : area;
            _refusedReadTime = Time.realtimeSinceStartupAsDouble;
        }

        /// <summary>
        /// The area of evaluations that could not read prefab mesh vertices, when RefusedReadDelay passed since the
        /// last refused read. The editor updater updates it again, so the placements and placement fields use the
        /// measured prefab sizes.
        /// </summary>
        internal bool TakeRefusedReadRetry(out Rect area)
        {
            area = _refusedReadArea ?? default;
            if (!_refusedReadArea.HasValue || Time.realtimeSinceStartupAsDouble - _refusedReadTime < RefusedReadDelay)
            {
                return false;
            }
            _refusedReadArea = null;
            return true;
        }

        /// <summary>Terrains that wait for a surface field map update.</summary>
        public int SurfaceFieldsPending => _surfaceFields?.Pending ?? 0;

        /// <summary>
        /// Updates the surface field map of at most one terrain, when a surface of the world uses the fields and no
        /// height update runs. The map of a terrain takes about one flow measurement.
        /// </summary>
        internal void StepSurfaceFields()
        {
            if (LoogaTerrainSurfaceFields.WantedCount == 0 || IsUpdating || !HeightsSynchronized) return;
            _surfaceFields ??= new SurfaceFieldMaps();
            CreateTextureEvaluator();
            using HeightSampling heights = CreateHeightSampling(_surfaceFields.Pending > 0 ? GetTiles(null) : null);
            _surfaceFields.Step(OwnedTerrains, _fieldMaps, heights.Get);
            // A player does not use the flow again, and the flow of a tile takes about 1 MB.
            if (Application.isPlaying && _surfaceFields.Pending == 0)
            {
                _fieldMaps.ClearFlow();
            }
        }

        /// <summary>True when the world has at least one texture modifier, enabled or not.</summary>
        public bool HasTextureModifiers => GetComponentInChildren<LoogaTextureModifier>(true);

        // A scene close removes the world and its lists of terrains whose GPU writes are not on the CPU. The terrain
        // assets stay loaded, so a reopen of the scene would see old CPU data that the editor does not show as changed.
        // The copy marks the terrain assets dirty, so a saved result is not trusted against them.
        private void SynchronizeBeforeClose()
        {
            WaitForPendingHeights();
            var written = new List<UnityEngine.Terrain>(_unsynchronized);
            written.AddRange(_texturesUnsynchronized);
            SynchronizeHeights();
            SynchronizeTextures();
#if UNITY_EDITOR
            foreach (UnityEngine.Terrain terrain in written)
            {
                if (!terrain || !terrain.terrainData) continue;
                UnityEditor.EditorUtility.SetDirty(terrain.terrainData);
            }
#endif
        }

        /// <summary>
        /// Synchronizes the CPU alphamaps of all written terrains. In the editor it marks the terrain assets as changed,
        /// because a copy from the GPU does not, and a scene save would not write the new alphamaps.
        /// </summary>
        public void SynchronizeTextures()
        {
            foreach (UnityEngine.Terrain terrain in _texturesUnsynchronized)
            {
                // Packed storage keeps the layers in its asset, not in the terrain data: the editor copies them there and
                // marks the asset changed, so the scene save writes it, as it writes changed terrain data.
                if (terrain && TextureStampEvaluator.StoresPacked(terrain, out LoogaTerrainSurfaceBinding binding))
                {
                    binding.StorePackedControls(false);
                    continue;
                }
                if (terrain && terrain.terrainData)
                {
                    terrain.terrainData.SyncTexture(TerrainData.AlphamapTextureName);
#if UNITY_EDITOR
                    if (!Application.isPlaying) UnityEditor.EditorUtility.SetDirty(terrain.terrainData);
#endif
                }
            }
            _texturesUnsynchronized.Clear();
        }

        // Writes the alphamaps of each tile and keeps its maps in place of the old ones.
        private void WriteTextures(List<TextureStampEvaluator.TileLayers> layers, Rect region)
        {
            using (StampSections.Measure(StampSection.AlphamapWrite))
            {
                WriteAlphamaps(layers);
            }
            NoteMissedSources(region);
            TexturesUpdated?.Invoke(region);
        }

        private void WriteAlphamaps(List<TextureStampEvaluator.TileLayers> layers)
        {
            RenderTexture previous = RenderTexture.active;
            try
            {
                foreach (TextureStampEvaluator.TileLayers tile in layers)
                {
                    if (TextureStampEvaluator.StoresPacked(tile.Terrain, out LoogaTerrainSurfaceBinding binding))
                    {
                        WritePacked(binding, _textureEvaluator.WriteAlphamapsWithMips(tile));
                        KeepTextureLayers(tile);
                        continue;
                    }
                    // One staging texture for all alphamaps of the tile: the GPU copies each one before the next write.
                    TerrainData data = tile.Terrain.terrainData;
                    RenderTexture staging = TextureStampEvaluator.CreateAlphamapTarget(data);
                    try
                    {
                        for (int m = 0; m < TextureStampEvaluator.AlphamapCount(data); m++)
                        {
                            _textureEvaluator.WriteAlphamap(tile, m, staging);
                            RenderTexture.active = staging;
                            data.CopyActiveRenderTextureToTexture(TerrainData.AlphamapTextureName, m,
                                new RectInt(0, 0, staging.width, staging.height), Vector2Int.zero, true);
                        }
                    }
                    finally
                    {
                        RenderTexture.ReleaseTemporary(staging);
                    }
                    KeepTextureLayers(tile);
                }
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        // The written tile waits for its synchronization, and its maps replace the old ones.
        private void KeepTextureLayers(TextureStampEvaluator.TileLayers tile)
        {
            _texturesUnsynchronized.Add(tile.Terrain);
            if (_textureLayers.TryGetValue(tile.Terrain, out TextureStampEvaluator.TileLayers old))
            {
                old.Dispose();
            }
            _textureLayers[tile.Terrain] = tile;
        }

        // Packed storage: the binding packs the alphamaps with their CPU mips into its live maps.
        internal static void WritePacked(LoogaTerrainSurfaceBinding binding, Texture2D[] alphamaps)
        {
            try
            {
                binding.WritePackedControls(alphamaps);
            }
            finally
            {
                foreach (Texture2D alphamap in alphamaps)
                {
                    DestroyImmediate(alphamap);
                }
            }
        }

        /// <summary>
        /// Writes the current alphamaps of a terrain of the world from its stored texture layer maps: one RGBA8 render
        /// texture for each four layers, at the control resolution, with the bytes that its terrain data alphamaps hold in
        /// alphamap storage. Readers of the texture layers use it in packed storage, where the terrain data has only
        /// small alphamaps. False when the world has no layer maps of the terrain yet. The caller releases the textures
        /// with RenderTexture.ReleaseTemporary.
        /// </summary>
        public bool TryWriteAlphamaps(UnityEngine.Terrain terrain, out RenderTexture[] alphamaps)
        {
            alphamaps = null;
            if (!terrain || !_textureLayers.TryGetValue(terrain, out TextureStampEvaluator.TileLayers tile) ||
                !tile.Load()) return false;
            CreateTextureEvaluator();
            alphamaps = _textureEvaluator.WriteAlphamaps(tile);
            return true;
        }

        /// <summary>The layer and weight maps of the last texture write, for each terrain.</summary>
        internal IReadOnlyDictionary<UnityEngine.Terrain, TextureStampEvaluator.TileLayers> TextureLayers =>
            _textureLayers;

        /// <summary>
        /// Takes layer and weight maps that describe the current alphamaps of a terrain, for example from a saved result.
        /// The world releases them later.
        /// </summary>
        internal void AdoptTextureLayers(TextureStampEvaluator.TileLayers tile)
        {
            if (_textureLayers.TryGetValue(tile.Terrain, out TextureStampEvaluator.TileLayers old))
            {
                old.Dispose();
            }
            _textureLayers[tile.Terrain] = tile;
        }

        /// <summary>True when the world has layer and weight maps of every terrain, so texture edits update regions.</summary>
        internal bool HasAllTextureLayers()
        {
            return HasTextureLayers(null);
        }

        // All texels of a terrain that the region covers are evaluated again, so it needs no stored maps.
        private bool HasTextureLayers(Rect? region)
        {
            foreach (UnityEngine.Terrain terrain in OwnedTerrains)
            {
                if (!terrain || !terrain.terrainData || region.HasValue && Covers(region.Value, terrain)) continue;
                if (!_textureLayers.TryGetValue(terrain, out TextureStampEvaluator.TileLayers tile) ||
                    !tile.HasContent || tile.Width != TextureStampEvaluator.ControlResolution(terrain))
                {
                    return false;
                }
            }
            return true;
        }

        private static bool Covers(Rect region, UnityEngine.Terrain terrain)
        {
            Rect rect = new StampTile(terrain).WorldRect;
            return region.xMin <= rect.xMin && region.yMin <= rect.yMin && region.xMax >= rect.xMax &&
                region.yMax >= rect.yMax;
        }

        // Reads the maps of the tiles that are only in their files. False when a file is not readable.
        private bool LoadTextureLayers(List<StampTile> tiles, Rect region)
        {
            foreach (StampTile tile in tiles)
            {
                bool stored = _textureLayers.TryGetValue(tile.Terrain, out TextureStampEvaluator.TileLayers layers);
                if (stored && layers.Load()) continue;
                if (!Covers(region, tile.Terrain)) return false;
                if (stored) ForgetTextureLayers(tile.Terrain);
            }
            return true;
        }

        private void ForgetTextureLayers(UnityEngine.Terrain terrain)
        {
            if (_textureLayers.Remove(terrain, out TextureStampEvaluator.TileLayers layers)) layers.Dispose();
        }

        private void ReleaseTextureLayers()
        {
            foreach (TextureStampEvaluator.TileLayers tile in _textureLayers.Values)
            {
                tile.Dispose();
            }
            _textureLayers.Clear();
        }
        #endregion

        #region Placement
        /// <summary>Gets the active placement modifiers (clear, object and detail stamps) in apply order.</summary>
        public void GetPlacementModifiers(List<LoogaPlacementModifier> modifiers)
        {
            UpgradeStampData();
            GetComponentsInChildren(false, modifiers);
            // A stamp that waits for the falloff texture of its texture source would apply over its whole box.
            modifiers.RemoveAll(modifier => !modifier.enabled || LoogaStampTextureSource.Waits(modifier));
        }

        /// <summary>Gets the active path clears. Their order has no effect.</summary>
        public void GetPathClears(List<LoogaPathClear> clears)
        {
            UpgradeStampData();
            GetComponentsInChildren(false, clears);
            clears.RemoveAll(clear => !clear.enabled);
        }

        /// <summary>The instance set of the last placement write, or null before the first write.</summary>
        public InstanceSet PlacementSet => _placementSet;

        /// <summary>The stored result of the last placement writes, or null before the first rebuild.</summary>
        internal StampPlacements StoredPlacements
        {
            get
            {
#if UNITY_EDITOR
                if (_keptPlacementsPath != null) ReadKeptPlacements();
#endif
                return _storedPlacements;
            }
        }

        /// <summary>
        /// True while the stored placements are those of the last script domain and nothing has read or changed them.
        /// </summary>
        internal bool ArePlacementsUnread
        {
            get
            {
#if UNITY_EDITOR
                return _keptPlacementsPath != null;
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// True when there are stored placements. It does not read the placements of the last script domain from their
        /// file.
        /// </summary>
        internal bool HasStoredPlacements => _storedPlacements != null || ArePlacementsUnread;

        /// <summary>
        /// Takes a placement result that equals the current instance set and detail layers, for example from a saved
        /// result, so the next placement update places only its region.
        /// </summary>
        internal void AdoptStoredPlacements(StampPlacements placements)
        {
            ForgetKeptPlacements();
            _storedPlacements = placements;
        }

        /// <summary>
        /// Evaluates the textures of some terrains and starts a GPU comparison with their current alphamaps. Nothing is
        /// written. Edges against terrains outside the list keep the stored maps, as in a region update. Null when the
        /// layer list of a terrain changed or a stored map is not readable: then all terrains must update.
        /// </summary>
        /// <param name="terrains">The terrains to check. Null checks all.</param>
        internal TextureStampEvaluator.AlphamapCheck StartTextureCheck(ICollection<UnityEngine.Terrain> terrains = null)
        {
            CreateTextureEvaluator();
            if (SyncTerrainLayers() > 0) return null;

            List<StampTile> tiles = GetTiles(null);
            if (terrains != null)
            {
                tiles.RemoveAll(tile => !terrains.Contains(tile.Terrain));
            }
            Dictionary<UnityEngine.Terrain, TextureStampEvaluator.TileLayers> stored =
                HasAllTextureLayers() ? _textureLayers : null;
            if (stored != null && !LoadTextureLayers(tiles, Rect.zero)) return null;
            List<TextureStampEvaluator.TileLayers> layers = EvaluateTextureLayers(tiles, null, stored);
            try
            {
                return _textureEvaluator.StartAlphamapCheck(layers);
            }
            finally
            {
                foreach (TextureStampEvaluator.TileLayers tile in layers)
                {
                    tile.Dispose();
                }
            }
        }

        /// <summary>The version of the stamp evaluation code. Saved results are valid only with the same version.</summary>
        internal static string StampCodeVersion => Geology.GeneratedReloadHandover.StampCodeVersion;

        /// <summary>True after a full texture rebuild since the scene load.</summary>
        internal bool TexturesRebuiltSinceLoad => _texturesRebuiltSinceLoad;

        /// <summary>True in the editor when the instance set has changes that the scene file does not hold.</summary>
        internal bool PlacementSetChanged
        {
            get
            {
#if UNITY_EDITOR
                return _placementSet && UnityEditor.EditorUtility.IsDirty(_placementSet);
#else
                return false;
#endif
            }
        }

        /// <summary>
        /// Evaluates the placements of all object stamps and the detail layers of all detail stamps on all terrains.
        /// The terrains and the instance set do not change. Each tile reads the current terrain heights and its texture
        /// layers before the edge copy.
        /// </summary>
        public StampPlacements EvaluatePlacements()
        {
            WaitForPendingPlacements();
            using PlacementRun run = BeginPlacements(null);
            while (!run.Step())
            {
            }
            return run.Placements;
        }

        /// <summary>
        /// Evaluates the placements and detail layers of all stamps, writes the placements into the instance set and
        /// the detail layers into the terrains. The world keeps the result for region updates.
        /// </summary>
        public void RebuildPlacements()
        {
            StampPlacements placements = EvaluatePlacements();
            FinishPlacements(new PlacementUpdate { Placements = placements, Region = WorldRect() });
        }

        /// <summary>
        /// Places the stamps again on the terrains that a world XZ rectangle touches. Then writes the instance set
        /// entries of the placed object stamps and, when detail stamps were placed, the detail layers of these
        /// terrains. Without a stored result, for example after a domain reload, it rebuilds all terrains.
        /// </summary>
        /// <param name="include">
        /// The changed modifiers, also disabled ones. Null places all modifiers again. Clear stamps and path clears always
        /// apply. When one detail stamp is included, all detail stamps are, because they share the detail layers.
        /// </param>
        /// <returns>The number of terrains placed.</returns>
        public int UpdatePlacementRegion(Rect worldRegion, Predicate<LoogaPlacementModifier> include = null)
        {
            WaitForPendingPlacements();
            PlacementUpdate update = PlaceRegion(worldRegion, include, true);
            if (update == null) return 0;
            FinishPlacements(update);
            return update.TileCount;
        }

        /// <summary>
        /// Like <see cref="UpdatePlacementRegion"/>, but returns before the GPU readbacks of the placements are done. It
        /// places at most a few terrains; each <see cref="CompletePendingPlacements"/> call places the next few, and
        /// writes the result when all are placed and read back. It first waits for an earlier pending update.
        /// </summary>
        /// <remarks>
        /// A wait for the GPU also waits for the frame that the GPU is still rendering, which in the editor can take much
        /// longer than the placement work.
        /// </remarks>
        /// <returns>The number of terrains placed.</returns>
        public int StartPlacementRegion(Rect worldRegion, Predicate<LoogaPlacementModifier> include = null)
        {
            return StartPlacementRegion(worldRegion, include, false);
        }

        /// <param name="texturesCurrent">
        /// True when the textures of the region are up to date with the stamps and heights. The texture filters then read
        /// the layers of the last texture write. False evaluates the layers of each terrain again.
        /// </param>
        internal int StartPlacementRegion(Rect worldRegion, Predicate<LoogaPlacementModifier> include,
            bool texturesCurrent)
        {
            WaitForPendingPlacements();
            PlacementUpdate update = PlaceRegion(worldRegion, include, false, texturesCurrent);
            if (update == null) return 0;
            _pendingPlacements = update;
            return update.TileCount;
        }

        /// <summary>True while a placement update of <see cref="StartPlacementRegion"/> waits for GPU readbacks.</summary>
        public bool PlacementsPending => _pendingPlacements != null;

        /// <summary>
        /// Places the next terrains of the pending placement update, and writes the update when all terrains are placed
        /// and their GPU readbacks are done. It does not wait.
        /// </summary>
        /// <returns>True when no placement update is pending.</returns>
        public bool CompletePendingPlacements()
        {
            if (_pendingPlacements == null) return true;
            PlacementUpdate update = _pendingPlacements;
            try
            {
                // Finished readbacks first: they free the readback budget for the next terrains.
                _placementEvaluator.CompleteReadbacks();
                if (!StepPlacements(update, PlacementTilesPerCall)) return false;
            }
            catch
            {
                _pendingPlacements = null;
                throw;
            }
            if (_placementEvaluator.IsPending(update.Placements)) return false;
            _pendingPlacements = null;
            NoteMissedSources(update.Region);
            FinishPlacements(update);
            return true;
        }

        /// <summary>
        /// Drops the pending placement update. Its GPU readbacks finish without a wait, and their results are not used.
        /// </summary>
        public void CancelPendingPlacements()
        {
            if (_pendingPlacements == null) return;
            _placementEvaluator?.Drop(_pendingPlacements.Placements);
            _pendingPlacements = null;
        }

        // Waits for the pending placement update and writes it. Synchronous updates call it first, so that an older
        // result does not replace a newer one.
        internal void WaitForPendingPlacements()
        {
            if (_pendingPlacements == null) return;
            // The second pass of a run needs the readbacks of the first. They do not finish on their own here, because no
            // frame passes: a loop without this wait did not end, and the editor hung in a script reload.
            while (!StepPlacements(_pendingPlacements, 1))
            {
                _placementEvaluator.CompleteReadbacks(true);
            }
            _placementEvaluator.CompleteReadbacks(true);
            CompletePendingPlacements();
        }

        // A placement evaluation and the stored results that it replaces.
        private sealed class PlacementUpdate
        {
            // The evaluation while terrains remain to place, otherwise null.
            internal PlacementRun Run;
            internal StampPlacements Placements;
            internal Rect Region;
            internal int TileCount;
            // Null replaces all stored results.
            internal List<UnityEngine.Terrain> Terrains;
            internal HashSet<LoogaObjectStamp> Stamps;
            internal bool Details;
        }

        // Places the stamps on the terrains that the region touches. Null when it touches no terrain.
        private PlacementUpdate PlaceRegion(Rect worldRegion, Predicate<LoogaPlacementModifier> include, bool wait,
            bool texturesCurrent = false)
        {
            NoteMissedSources(worldRegion);
            if (StoredPlacements == null)
            {
                // The rebuild waits for its readbacks: it runs once after a reload, and open readbacks of all terrains
                // across frames need much more GPU memory.
                using PlacementRun rebuild = BeginPlacements(null, null, true, texturesCurrent);
                while (!rebuild.Step())
                {
                }
                return new PlacementUpdate { Placements = rebuild.Placements, Region = WorldRect(),
                    TileCount = rebuild.TileCount };
            }
            // The stamps whose stored result changes: included stamps, also disabled ones, and destroyed stamps.
            var stamps = new HashSet<LoogaObjectStamp>();
            bool details = false;
            bool sourceChanged = include == null;
            bool readers = false;
            var all = new List<LoogaPlacementModifier>();
            GetComponentsInChildren(true, all);
            foreach (LoogaPlacementModifier modifier in all)
            {
                readers |= modifier.isActiveAndEnabled && ReadsPlacementFields(modifier);
                if (include != null && !include(modifier)) continue;
                if (modifier is LoogaObjectStamp stamp)
                {
                    stamps.Add(stamp);
                    sourceChanged |= PlacesBeforeFields(stamp);
                }
                details |= modifier is LoogaDetailStamp;
            }
            foreach (LoogaObjectStamp stored in StoredPlacements.Stamps)
            {
                if (!stored)
                {
                    // A destroyed stamp can have been a field source.
                    stamps.Add(stored);
                    sourceChanged = true;
                }
            }
            // A changed field source moves the placement fields around its placements. The stamps that read them
            // place again, also on the terrains next to the region.
            if (readers && sourceChanged)
            {
                worldRegion = Grow(worldRegion, PlacementFieldMaps.UpdateMargin);
                // In hierarchy order: a clear stamp works on the stamps before it.
                var earlier = new List<LoogaObjectStamp>();
                foreach (LoogaPlacementModifier modifier in all)
                {
                    bool reads = ReadsPlacementFields(modifier);
                    if (modifier is LoogaObjectStamp stamp)
                    {
                        if (reads) stamps.Add(stamp);
                        // The evaluation places a field source before the fields, so these clears do not change it.
                        if (!PlacesBeforeFields(stamp)) earlier.Add(stamp);
                    }
                    else if (reads && modifier is LoogaClearStamp { isActiveAndEnabled: true } clear)
                    {
                        if (clear.ClearObjects) stamps.UnionWith(earlier);
                        details |= clear.ClearDetails;
                    }
                    details |= reads && modifier is LoogaDetailStamp;
                }
            }
            List<StampTile> tiles = GetTiles(worldRegion);
            if (tiles.Count == 0) return null;

            PlacementRun run = BeginPlacements(modifier => modifier is LoogaClearStamp ||
                (modifier is LoogaObjectStamp stamp && stamps.Contains(stamp)) ||
                (modifier is LoogaDetailStamp && details), tiles, wait, texturesCurrent);
            var update = new PlacementUpdate
            {
                Run = run,
                Placements = run.Placements,
                Region = worldRegion,
                TileCount = tiles.Count,
                Terrains = tiles.ConvertAll(tile => tile.Terrain),
                Stamps = stamps,
                Details = details
            };
            StepPlacements(update, wait ? int.MaxValue : PlacementTilesPerCall);
            return update;
        }

        // Places up to a number of further terrains of an update. True when all terrains are placed.
        private static bool StepPlacements(PlacementUpdate update, int count)
        {
            for (int placed = 0; update.Run != null && placed < count; placed++)
            {
                if (!update.Run.Step()) continue;
                update.Run.Dispose();
                update.Run = null;
            }
            return update.Run == null;
        }

        // Stores the placements of an update and writes them into the instance set and the terrains.
        private void FinishPlacements(PlacementUpdate update)
        {
            if (update.Terrains == null)
            {
                var painted = new List<int>(update.Placements.DetailLayers);
                // A layer that the stamps painted before and do not paint now is written empty, so it is cleared.
                if (StoredPlacements != null)
                {
                    foreach (int layer in StoredPlacements.DetailLayers)
                    {
                        update.Placements.RegisterDetailLayer(layer);
                    }
                }
                foreach (int layer in _paintedDetailLayers)
                {
                    update.Placements.RegisterDetailLayer(layer);
                }
                WritePlacements(update.Placements);
                WriteDetails(update.Placements);
                _storedPlacements = update.Placements;
                _paintedDetailLayers = painted;
            }
            else
            {
                // The detail layers that the terrains hold before the update, so only the changed areas are written.
                DetailState previous = update.Details ? new DetailState(StoredPlacements, update.Terrains) : null;
                StoredPlacements.Replace(update.Placements, update.Terrains, update.Stamps, update.Details);
                // Earlier pruning stamps prune later ones on all terrains, so every pruning stamp can change. The write
                // keeps the entries that did not change.
                IEnumerable<LoogaObjectStamp> written = update.Stamps;
                IReadOnlyList<LoogaObjectStamp> pruning = StoredPlacements.PruningStamps();
                if (pruning.Count > 0)
                {
                    var stamps = new HashSet<LoogaObjectStamp>(update.Stamps);
                    stamps.UnionWith(pruning);
                    written = stamps;
                }
                WritePlacementEntries(StoredPlacements, written);
                if (update.Details)
                {
                    WriteDetails(StoredPlacements, update.Terrains, previous);
                    // A region write adds new layers only. The next full write removes the layers of removed stamps.
                    foreach (int layer in update.Placements.DetailLayers)
                    {
                        if (!_paintedDetailLayers.Contains(layer)) _paintedDetailLayers.Add(layer);
                    }
                }
            }
            RefreshPlacementFieldTextures(update);
            PlacementsUpdated?.Invoke(update.Region);
        }

        // Texture stamps read the placement fields from the stored placements. When an update changed the placements of
        // field sources, the textures of these stamps update again. The placements do not read these stamps, so no
        // further update follows.
        private void RefreshPlacementFieldTextures(PlacementUpdate update)
        {
            bool sources = update.Terrains == null;
            if (!sources)
            {
                foreach (LoogaObjectStamp stamp in update.Stamps)
                {
                    sources |= !stamp || PlacesBeforeFields(stamp);
                }
            }
            if (!sources) return;
            Rect region = Grow(update.Region, PlacementFieldMaps.UpdateMargin);
            var modifiers = new List<LoogaTextureModifier>();
            GetTextureModifiers(modifiers);
            Rect? readers = null;
            foreach (LoogaTextureModifier modifier in modifiers)
            {
                if (modifier is not LoogaTextureStamp { ReadsPlacementFields: true }) continue;
                Rect cull = modifier.GetCullRect();
                if (!cull.Overlaps(region)) continue;
                Rect part = Rect.MinMaxRect(Mathf.Max(cull.xMin, region.xMin), Mathf.Max(cull.yMin, region.yMin),
                    Mathf.Min(cull.xMax, region.xMax), Mathf.Min(cull.yMax, region.yMax));
                readers = readers.HasValue
                    ? Rect.MinMaxRect(Mathf.Min(readers.Value.xMin, part.xMin), Mathf.Min(readers.Value.yMin, part.yMin),
                        Mathf.Max(readers.Value.xMax, part.xMax), Mathf.Max(readers.Value.yMax, part.yMax))
                    : part;
            }
            if (readers.HasValue)
            {
                UpdateTextureRegion(readers.Value);
            }
        }

        /// <summary>
        /// Starts an evaluation that places one terrain for each <see cref="PlacementRun.Step"/> call, so that an editor
        /// tick reads back only one tile.
        /// </summary>
        /// <param name="include">Keeps only the modifiers that it accepts. Null keeps all. Path clears always apply.</param>
        /// <param name="tiles">The terrains to place. Null places all.</param>
        /// <param name="wait">False does not wait for the GPU readbacks, see <see cref="StartPlacementRegion"/>.</param>
        /// <param name="texturesCurrent">See <see cref="StartPlacementRegion(Rect, Predicate{LoogaPlacementModifier}, bool)"/>.</param>
        internal PlacementRun BeginPlacements(Predicate<LoogaPlacementModifier> include, List<StampTile> tiles = null,
            bool wait = true, bool texturesCurrent = false)
        {
            var modifiers = new List<LoogaPlacementModifier>();
            GetPlacementModifiers(modifiers);
            if (include != null)
            {
                modifiers.RemoveAll(modifier => !include(modifier));
            }
            var pathClears = new List<LoogaPathClear>();
            GetPathClears(pathClears);
            var textureModifiers = new List<LoogaTextureModifier>();
            GetTextureModifiers(textureModifiers);
            tiles ??= GetTiles(null);
            var ordered = new List<StampTile>(tiles.Count);
            foreach (int i in NextSweep(tiles.Count))
            {
                ordered.Add(tiles[i]);
            }
            return new PlacementRun(this, ordered, modifiers, pathClears, textureModifiers, CreateFieldSources(ordered),
                wait, texturesCurrent);
        }

        // The placements that the placement fields read during an evaluation of the tiles. The run sets the evaluated
        // placements; the stored result gives the sources on the other terrains.
        private PlacementFieldSources CreateFieldSources(List<StampTile> tiles)
        {
            var sources = new PlacementFieldSources { Stored = StoredPlacements };
            var modifiers = new List<LoogaPlacementModifier>();
            GetPlacementModifiers(modifiers);
            foreach (LoogaPlacementModifier modifier in modifiers)
            {
                if (modifier is LoogaObjectStamp stamp && PlacesBeforeFields(stamp))
                {
                    sources.Stamps.Add(stamp);
                }
            }
            foreach (StampTile tile in tiles)
            {
                sources.CurrentTerrains.Add(tile.Terrain);
            }
            return sources;
        }

        /// <summary>True when a placement modifier reads a placement field. A field source ignores them.</summary>
        internal static bool ReadsPlacementFields(LoogaPlacementModifier modifier)
        {
            return modifier switch
            {
                LoogaObjectStamp stamp => !stamp.IsFieldSource &&
                    TerrainFieldMaps.UsesPlacements(stamp.FieldFilter, stamp.FieldFilter2),
                LoogaDetailStamp stamp => TerrainFieldMaps.UsesPlacements(stamp.FieldFilter, stamp.FieldFilter2),
                LoogaClearStamp stamp => TerrainFieldMaps.UsesPlacements(stamp.FieldFilter, stamp.FieldFilter2),
                _ => false
            };
        }

        /// <summary>
        /// True when an evaluation places the modifier before it builds the placement fields: a field source, or a stamp
        /// that can prune a field source. A pruning stamp that reads placement fields must place after them, so the
        /// fields do not take its pruning into account.
        /// </summary>
        internal static bool PlacesBeforeFields(LoogaPlacementModifier modifier)
        {
            return modifier is LoogaObjectStamp stamp &&
                (stamp.IsFieldSource || (stamp.Prunes && !stamp.PruneSelfOnly && !ReadsPlacementFields(stamp)));
        }

        /// <summary>
        /// Adds the done placement readbacks to their outputs, and waits for them when wait is true. True when no
        /// readback for the output is open.
        /// </summary>
        internal bool CompletePlacementReadbacks(StampPlacements output, bool wait)
        {
            _placementEvaluator?.CompleteReadbacks(wait);
            return _placementEvaluator == null || !_placementEvaluator.IsPending(output);
        }

        // Tile order of the next sweep over the tiles. The spline and water fields of all tiles do not fit the cache
        // budget, so each sweep goes the other way: the fields of the last tiles of one sweep are still in the cache
        // for the first tiles of the next. Tiles are evaluated independently, so the order has no effect on the result.
        private int[] NextSweep(int count)
        {
            var order = new int[count];
            for (int i = 0; i < count; i++)
            {
                order[i] = _sweepBackward ? count - 1 - i : i;
            }
            _sweepBackward = !_sweepBackward;
            return order;
        }

        // Places one tile. The texture layers come from a texture evaluation of the tile without the edge copy: with
        // texturesCurrent the one of the last texture write, when the world still has it. The field sources give the
        // placement fields; null turns the placement field filters off.
        internal void PlaceTile(in StampTile tile, List<LoogaPlacementModifier> modifiers, List<LoogaPathClear> pathClears,
            List<LoogaTextureModifier> textureModifiers, StampPlacements output, PlacementFieldSources fieldSources,
            bool wait = true, bool texturesCurrent = false)
        {
            using StampSections.Scope section = StampSections.Measure(StampSection.PlacementTile);
            CreateTextureEvaluator();
            _placementEvaluator ??= new PlacementEvaluator(_evaluator.DistanceFields, _evaluator.WaterFields);
            bool needsLayers = false;
            bool needsFields = false;
            bool needsFlow = false;
            bool needsPlacementFields = false;
            bool needsSteepness = false;
            foreach (LoogaPlacementModifier modifier in modifiers)
            {
                needsLayers |= modifier is LoogaObjectStamp { TextureFilterEnabled: true } or
                    LoogaDetailStamp { TextureFilterEnabled: true } or LoogaClearStamp { TextureFilterEnabled: true };
                needsPlacementFields |= fieldSources != null && ReadsPlacementFields(modifier) &&
                    modifier.Touches(tile.WorldRect);
                float reach = TerrainFieldReachOf(modifier);
                bool readsSlope = ReadsSlope(modifier);
                if (reach <= 0f && !readsSlope || !modifier.Touches(tile.WorldRect)) continue;
                needsSteepness |= readsSlope;
                if (reach <= 0f) continue;
                needsFields = true;
                needsFlow |= reach >= TerrainFieldMaps.FlowReach;
            }
            using HeightSampling heights = CreateHeightSampling(new[] { tile });
            TextureStampEvaluator.TileLayers layers = null;
            if (needsLayers)
            {
                using (StampSections.Measure(StampSection.PlacementTextureLayers))
                {
                    bool stored = texturesCurrent &&
                        _textureLayers.TryGetValue(tile.Terrain, out TextureStampEvaluator.TileLayers written) &&
                        written.HasRawBorders &&
                        written.Width == TextureStampEvaluator.ControlResolution(tile.Terrain) && written.Load();
                    layers = stored ? _textureLayers[tile.Terrain].CopyRaw() :
                        _textureEvaluator.EvaluateTile(tile, textureModifiers, heights.Get, _fieldMaps);
                }
            }
            if (layers != null)
            {
                _peakTileLayerBytes = Math.Max(_peakTileLayerBytes,
                    2L * layers.Layers.width * layers.Layers.height * 4);
            }
            try
            {
                TerrainFieldMaps.TileFields fields = needsFields ? _fieldMaps.Get(tile, heights.Get, needsFlow) : null;
                Texture placementFields = null;
                if (needsPlacementFields)
                {
                    _placementFieldMaps ??= new PlacementFieldMaps();
                    placementFields = _placementFieldMaps.Build(tile, fieldSources, OwnedTerrains);
                }
                RenderTexture steepness = needsSteepness ? _fieldMaps.GetSteepness(tile, heights.Get) : null;
                _placementEvaluator.EvaluateTile(tile, modifiers, pathClears, PathMaskSize(),
                    heights.Get(tile.Terrain), steepness, layers, fields, placementFields, output, wait);
                NoteRefusedReads(tile.WorldRect);
            }
            finally
            {
                layers?.Dispose();
                _fieldMaps.Release();
            }
        }

        private static bool ReadsSlope(LoogaPlacementModifier modifier)
        {
            return modifier is LoogaObjectStamp { SlopeFilter: { Enabled: true } } or
                LoogaDetailStamp { SlopeFilter: { Enabled: true } } or LoogaClearStamp { SlopeFilter: { Enabled: true } };
        }

        // Reach of the field filters of a placement modifier in metres, 0 when it uses none.
        private static float TerrainFieldReachOf(LoogaPlacementModifier modifier)
        {
            return modifier switch
            {
                LoogaObjectStamp stamp => TerrainFieldMaps.ReachOf(stamp.FieldFilter, stamp.FieldFilter2),
                LoogaDetailStamp stamp => TerrainFieldMaps.ReachOf(stamp.FieldFilter, stamp.FieldFilter2),
                LoogaClearStamp stamp => TerrainFieldMaps.ReachOf(stamp.FieldFilter, stamp.FieldFilter2),
                _ => 0f
            };
        }

        /// <summary>
        /// Writes placements into the instance set of the world: one entry for each stamp and prefab. Prototypes with
        /// the same prefab share an entry. Unchanged entries keep their data. Entries of other owners are removed.
        /// </summary>
        public void WritePlacements(StampPlacements placements)
        {
            WritePlacementEntries(placements, placements.Stamps);
        }

        // Writes the entries of some stamps of the placements. Entries of owners that the placements do not contain are
        // removed. An entry stays when its placements and everything else that it depends on are the same as at its last
        // write: a conversion of all placements took 1.9 s for each edit (565,000 objects).
        private void WritePlacementEntries(StampPlacements placements, IEnumerable<LoogaObjectStamp> stamps)
        {
            using StampSections.Scope section = StampSections.Measure(StampSection.InstanceSetWrite);
            InstanceSet set = AcquirePlacementSet();
            Matrix4x4 worldToSet = set.transform.worldToLocalMatrix;
            int rise = RiseVersion();
            if (_writtenSet != set || set.Revision != _writtenSetRevision || !worldToSet.Equals(_writtenMatrix) ||
                rise != _writtenRise)
            {
                _writtenPlacements.Clear();
            }
            // An exception in the write leaves no valid state.
            _writtenSet = null;
            // The lists are reused for each stamp: SetEntry copies the placements, and the other calls only read them.
            Dictionary<GameObject, List<InstanceSet.Placement>> byPrefab = _placementsByPrefab;
            foreach (LoogaObjectStamp stamp in stamps)
            {
                if (!stamp || !placements.Contains(stamp)) continue;
                Dictionary<GameObject, ulong> hashes = HashPlacements(placements, stamp);
                _writtenPlacements.TryGetValue(stamp, out Dictionary<GameObject, ulong> writtenHashes);
                byPrefab.Clear();
                int usedLists = 0;
                for (int p = 0; p < stamp.Prototypes.Count; p++)
                {
                    // A prototype without placements writes no entry (an empty entry is removed): its prefab does not
                    // load. RemoveOtherPrototypes removes an earlier entry of it.
                    if (!placements.Any(stamp, p)) continue;
                    GameObject prefab = stamp.Prototypes[p].Prefab;
                    if (!prefab) continue;
                    if (writtenHashes != null && writtenHashes.TryGetValue(prefab, out ulong hash) &&
                        hash == hashes[prefab]) continue;
                    if (!byPrefab.TryGetValue(prefab, out List<InstanceSet.Placement> list))
                    {
                        if (usedLists == _placementLists.Count) _placementLists.Add(new List<InstanceSet.Placement>());
                        list = _placementLists[usedLists++];
                        list.Clear();
                        byPrefab.Add(prefab, list);
                    }
                    placements.AddConverted(stamp, p, worldToSet, list, _rises.Count > 0 ? GroundRiseAt : null,
                        stamp.RaisesGround ? stamp.RaiseLift : 1f);
                }
                foreach (KeyValuePair<GameObject, List<InstanceSet.Placement>> pair in byPrefab)
                {
                    // A fixed order lets an unchanged entry match its saved placements.
                    pair.Value.Sort(PlacementOrder);
                    if (!set.MatchesEntry(stamp, pair.Key, pair.Value, stamp.Colliders, stamp.InstanceGroup))
                    {
                        set.SetEntry(stamp, pair.Key, pair.Value, stamp.Colliders, stamp.InstanceGroup);
                    }
                    WriteEffectors(set, stamp, pair.Key, pair.Value);
                }
                set.RemoveOtherPrototypes(stamp, hashes.Keys);
                _writtenPlacements[stamp] = hashes;
            }
            byPrefab.Clear();
            HashSet<UnityEngine.Object> owners = _placementOwners;
            owners.Clear();
            foreach (LoogaObjectStamp stamp in placements.Stamps)
            {
                if (stamp)
                {
                    owners.Add(stamp);
                }
            }
            set.RemoveOtherOwners(owners);
            foreach (LoogaObjectStamp stamp in new List<LoogaObjectStamp>(_writtenPlacements.Keys))
            {
                if (!owners.Contains(stamp)) _writtenPlacements.Remove(stamp);
            }
            owners.Clear();
            _writtenSet = set;
            _writtenSetRevision = set.Revision;
            _writtenMatrix = worldToSet;
            _writtenRise = rise;
        }

        // For each prefab of a stamp, a hash of its placements and of the stamp settings.
        private static Dictionary<GameObject, ulong> HashPlacements(StampPlacements placements, LoogaObjectStamp stamp)
        {
            using StampSections.Scope section = StampSections.Measure(StampSection.PlacementHash);
            var hashes = new Dictionary<GameObject, ulong>();
            for (int p = 0; p < stamp.Prototypes.Count; p++)
            {
                if (!placements.Any(stamp, p)) continue;
                GameObject prefab = stamp.Prototypes[p].Prefab;
                if (!prefab) continue;
                if (!hashes.TryGetValue(prefab, out ulong hash)) hash = (uint)stamp.Revision;
                hashes[prefab] = hash + placements.Hash(stamp, p);
            }
            return hashes;
        }

        /// <summary>
        /// Writes the material effector values of one stamp again from the stored placements. A Material Effector calls
        /// it after a change, so the placements stay and only the effector values change.
        /// </summary>
        public void RewriteEffectors(LoogaObjectStamp stamp)
        {
            if (!stamp || StoredPlacements == null || !StoredPlacements.Contains(stamp)) return;

            // The effector is no part of the hashes.
            _writtenPlacements.Remove(stamp);
            _rewriteStamps[0] = stamp;
            WritePlacementEntries(StoredPlacements, _rewriteStamps);
            _rewriteStamps[0] = null;
        }

        // The effector values of one stamp and prefab entry. A stamp without an enabled effector clears them.
        private void WriteEffectors(InstanceSet set, LoogaObjectStamp stamp, GameObject prefab,
            List<InstanceSet.Placement> placements)
        {
            bool built = stamp.TryGetComponent(out LoogaMaterialEffector effector) && effector.isActiveAndEnabled &&
                effector.Build(prefab, placements, _effectorProperties, _effectorOperations, _effectorValues);
            if (!built)
            {
                _effectorProperties.Clear();
                _effectorOperations.Clear();
                _effectorValues.Clear();
            }
            if (set.MatchesEntryEffectors(stamp, prefab, _effectorProperties, _effectorOperations, _effectorValues)) return;

            set.SetEntryEffectors(stamp, prefab, _effectorProperties, _effectorOperations, _effectorValues);
        }

        private readonly LoogaObjectStamp[] _rewriteStamps = new LoogaObjectStamp[1];
        private readonly List<string> _effectorProperties = new();
        private readonly List<InstanceEffectorOperation> _effectorOperations = new();
        private readonly List<Vector4> _effectorValues = new();
        // Reused by WritePlacementEntries, so a placement write makes no new lists after the first.
        private readonly Dictionary<GameObject, List<InstanceSet.Placement>> _placementsByPrefab = new();
        private readonly List<List<InstanceSet.Placement>> _placementLists = new();
        private readonly HashSet<UnityEngine.Object> _placementOwners = new();
        // The state of the last placement write: the hash of each entry (HashPlacements), the instance set and the ground
        // rise. An entry is current while they stay the same.
        private readonly Dictionary<LoogaObjectStamp, Dictionary<GameObject, ulong>> _writtenPlacements = new();
        [NonSerialized] private InstanceSet _writtenSet;
        [NonSerialized] private int _writtenSetRevision;
        [NonSerialized] private Matrix4x4 _writtenMatrix;
        [NonSerialized] private int _writtenRise;
        // List.Sort with a Comparison wraps it in a new comparer for each call. Both sorts use Array.Sort with a comparer.
        private static readonly IComparer<InstanceSet.Placement> PlacementOrder =
            Comparer<InstanceSet.Placement>.Create(StampPlacements.Compare);

        /// <summary>
        /// Writes the detail layers into the terrains. Each layer that a detail stamp paints is replaced on every owned
        /// terrain. A terrain that no stamp of the layer touches gets an empty layer. Other layers do not change.
        /// </summary>
        public void WriteDetails(StampPlacements placements)
        {
            WriteDetails(placements, OwnedTerrains);
        }

        // The detail layers that terrains hold: the stored layers and the painted layer list before an update.
        private sealed class DetailState
        {
            private readonly Dictionary<UnityEngine.Terrain, Dictionary<int, byte[]>> _layers = new();
            private readonly HashSet<int> _painted;

            internal DetailState(StampPlacements placements, IEnumerable<UnityEngine.Terrain> terrains)
            {
                _painted = new HashSet<int>(placements.DetailLayers);
                foreach (UnityEngine.Terrain terrain in terrains)
                {
                    var layers = new Dictionary<int, byte[]>();
                    foreach (int layer in _painted)
                    {
                        if (placements.TryGetDetailLayer(terrain, layer, out byte[] values))
                        {
                            layers[layer] = values;
                        }
                    }
                    _layers[terrain] = layers;
                }
            }

            // False when the terrain layer is not known: a layer that no detail stamp painted can hold other data.
            internal bool TryGet(UnityEngine.Terrain terrain, int layer, out byte[] values)
            {
                values = null;
                if (!_painted.Contains(layer) || !_layers.TryGetValue(terrain, out Dictionary<int, byte[]> layers))
                {
                    return false;
                }
                layers.TryGetValue(layer, out values);
                return true;
            }
        }

        // With a previous state, only the changed area of each layer is written, and the vegetation provider refreshes
        // only that area. A null state writes every layer in full.
        private static void WriteDetails(StampPlacements placements, IEnumerable<UnityEngine.Terrain> terrains,
            DetailState previous = null)
        {
            foreach (UnityEngine.Terrain terrain in terrains)
            {
                if (!terrain || !terrain.terrainData) continue;
                TerrainData data = terrain.terrainData;
                int layerCount = data.detailPrototypes.Length;
                int resolution = data.detailResolution;
                int[,] values = null;
                RectInt? changed = null;
                foreach (int layer in placements.DetailLayers)
                {
                    if (layer >= layerCount) continue;
                    if (previous != null && previous.TryGet(terrain, layer, out byte[] old))
                    {
                        placements.TryGetDetailLayer(terrain, layer, out byte[] current);
                        RectInt area;
                        using (StampSections.Measure(StampSection.DetailConversion))
                        {
                            area = ChangedDetailArea(Valid(old, resolution), Valid(current, resolution), resolution);
                        }
                        if (area.width <= 0) continue;
                        WriteDetailArea(data, layer, Valid(current, resolution), resolution, area);
                        changed = changed.HasValue ? Union(changed.Value, area) : area;
                        continue;
                    }
                    values ??= new int[resolution, resolution];
                    changed = new RectInt(0, 0, resolution, resolution);
                    using (StampSections.Measure(StampSection.DetailConversion))
                    {
                        if (placements.TryGetDetailLayer(terrain, layer, out byte[] bytes) &&
                            bytes.Length == resolution * resolution)
                        {
                            ExpandDetailLayer(bytes, values, resolution);
                        }
                        else
                        {
                            Array.Clear(values, 0, values.Length);
                        }
                    }
                    using (StampSections.Measure(StampSection.DetailWrite))
                    {
                        data.SetDetailLayer(0, 0, layer, values);
                    }
                }
                // Unity reports no detail changes, so the vegetation provider and the grass read the terrain again.
                if (changed.HasValue && LoogaTerrainTile.TryGet(terrain, out LoogaSoft.Terrain.Instances.TerrainVegetationProvider provider))
                {
                    provider.InvalidateDetails(changed.Value);
                }
                if (changed.HasValue)
                {
                    LoogaSoft.Terrain.Grass.ProceduralGrassRenderer.InvalidateDetails(terrain, changed.Value);
                }
            }
        }

        // A stored layer without the detail resolution counts as empty, as in the full write.
        private static byte[] Valid(byte[] values, int resolution)
        {
            return values != null && values.Length == resolution * resolution ? values : null;
        }

        private static RectInt Union(RectInt a, RectInt b)
        {
            int xMin = Mathf.Min(a.xMin, b.xMin);
            int yMin = Mathf.Min(a.yMin, b.yMin);
            return new RectInt(xMin, yMin, Mathf.Max(a.xMax, b.xMax) - xMin, Mathf.Max(a.yMax, b.yMax) - yMin);
        }

        // Bounds of the texels that differ between two detail layers. A null layer is empty.
        [BurstCompile(CompileSynchronously = true)]
        private unsafe struct ChangedDetailAreaJob : IJob
        {
            [NativeDisableUnsafePtrRestriction] public byte* Old;
            [NativeDisableUnsafePtrRestriction] public byte* New;
            public int Width;
            public NativeReference<RectInt> Area;

            public void Execute()
            {
                int xMin = Width, yMin = Width, xMax = -1, yMax = -1;
                for (int y = 0; y < Width; y++)
                {
                    int row = y * Width;
                    for (int x = 0; x < Width; x++)
                    {
                        int before = Old == null ? 0 : Old[row + x];
                        int after = New == null ? 0 : New[row + x];
                        if (before == after) continue;
                        if (x < xMin) xMin = x;
                        if (x > xMax) xMax = x;
                        if (y < yMin) yMin = y;
                        yMax = y;
                    }
                }
                Area.Value = xMax < 0 ? default : new RectInt(xMin, yMin, xMax - xMin + 1, yMax - yMin + 1);
            }
        }

        private static unsafe RectInt ChangedDetailArea(byte[] old, byte[] current, int resolution)
        {
            if (old == null && current == null) return default;
            using var area = new NativeReference<RectInt>(Allocator.TempJob);
            fixed (byte* before = old)
            fixed (byte* after = current)
            {
                new ChangedDetailAreaJob { Old = before, New = after, Width = resolution, Area = area }.Run();
            }
            return area.Value;
        }

        // Writes one area of a detail layer. A null layer writes zeros.
        private static void WriteDetailArea(TerrainData data, int layer, byte[] bytes, int resolution, RectInt area)
        {
            var values = new int[area.height, area.width];
            using (StampSections.Measure(StampSection.DetailConversion))
            {
                if (bytes != null)
                {
                    for (int z = 0; z < area.height; z++)
                    {
                        int row = (area.y + z) * resolution + area.x;
                        for (int x = 0; x < area.width; x++)
                        {
                            values[z, x] = bytes[row + x];
                        }
                    }
                }
            }
            using (StampSections.Measure(StampSection.DetailWrite))
            {
                data.SetDetailLayer(area.x, area.y, layer, values);
            }
        }

        // Copies detail bytes into the int values of SetDetailLayer, one row for each job index.
        [BurstCompile(CompileSynchronously = true)]
        private unsafe struct ExpandDetailJob : IJobParallelFor
        {
            [NativeDisableUnsafePtrRestriction] public byte* Bytes;
            [NativeDisableUnsafePtrRestriction] public int* Values;
            public int Width;

            public void Execute(int row)
            {
                int start = row * Width;
                for (int x = 0; x < Width; x++)
                {
                    Values[start + x] = Bytes[start + x];
                }
            }
        }

        private static unsafe void ExpandDetailLayer(byte[] bytes, int[,] values, int resolution)
        {
            fixed (byte* source = bytes)
            fixed (int* target = &values[0, 0])
            {
                new ExpandDetailJob { Bytes = source, Values = target, Width = resolution }
                    .Schedule(resolution, 32).Complete();
            }
        }

        // Path mask resolution: the first terrain's heightmap resolution - 1 or its alphamap
        // resolution, whichever is larger, clamped to 512..1024.
        private int PathMaskSize()
        {
            foreach (UnityEngine.Terrain terrain in OwnedTerrains)
            {
                if (!terrain || !terrain.terrainData) continue;
                TerrainData data = terrain.terrainData;
                return Mathf.Clamp(Mathf.Max(data.heightmapResolution - 1, TextureStampEvaluator.ControlResolution(terrain)),
                    512, 1024);
            }
            return 512;
        }

        private InstanceSet AcquirePlacementSet()
        {
            if (_placementSet) return _placementSet;
            if (!TryGetComponent(out _placementSet))
            {
                _placementSet = gameObject.AddComponent<InstanceSet>();
            }
            // Looga Terrain shows the settings of the set, so the Inspector hides both components beside it.
            _placementSet.hideFlags |= hideFlags & HideFlags.HideInInspector;
            if (TryGetComponent(out LoogaTerrain terrain))
            {
                terrain.ApplyPlacedObjects();
            }
            return _placementSet;
        }
        #endregion
    }

    /// <summary>An evaluation of the placements that places one terrain for each <see cref="Step"/> call.</summary>
    internal sealed class PlacementRun : IDisposable
    {
        private readonly LoogaStampWorld _world;
        private readonly List<StampTile> _tiles;
        private readonly List<LoogaPlacementModifier> _modifiers;
        private readonly List<LoogaPathClear> _pathClears;
        private readonly List<LoogaTextureModifier> _textureModifiers;
        private readonly bool _wait;
        private readonly bool _texturesCurrent;
        // The placement fields of the run, or null when no stamp of the run reads them.
        private readonly PlacementFieldSources _fieldSources;
        // The first pass places the field sources and the stamps that prune them (PlacesBeforeFields) on all terrains, with
        // the clears that do not read placement fields. The second pass places the other stamps and reads the placements
        // of the first. Null without a first pass.
        private readonly List<LoogaPlacementModifier> _sources;
        private int _next;
        private int _nextSource;
        private bool _sourcesRead;

        internal PlacementRun(LoogaStampWorld world, List<StampTile> tiles, List<LoogaPlacementModifier> modifiers,
            List<LoogaPathClear> pathClears, List<LoogaTextureModifier> textureModifiers,
            PlacementFieldSources fieldSources, bool wait = true, bool texturesCurrent = false)
        {
            _world = world;
            _wait = wait;
            _texturesCurrent = texturesCurrent;
            _tiles = tiles;
            _modifiers = modifiers;
            _pathClears = pathClears;
            _textureModifiers = textureModifiers;
            bool sources = false;
            bool readers = false;
            var layers = new List<int>();
            foreach (LoogaPlacementModifier modifier in modifiers)
            {
                if (modifier is LoogaObjectStamp stamp)
                {
                    Placements.Register(stamp);
                    sources |= LoogaStampWorld.PlacesBeforeFields(stamp);
                }
                else if (modifier is LoogaDetailStamp detail)
                {
                    detail.GetDetailLayers(layers);
                    foreach (int layer in layers)
                    {
                        Placements.RegisterDetailLayer(layer);
                    }
                }
                readers |= LoogaStampWorld.ReadsPlacementFields(modifier);
            }
            if (!readers || fieldSources == null) return;
            _fieldSources = fieldSources;
            _fieldSources.Current = Placements;
            if (!sources) return;
            _sources = modifiers.FindAll(modifier => LoogaStampWorld.PlacesBeforeFields(modifier) ||
                (modifier is LoogaClearStamp && !LoogaStampWorld.ReadsPlacementFields(modifier)));
            _modifiers = modifiers.FindAll(modifier => !LoogaStampWorld.PlacesBeforeFields(modifier));
        }

        internal StampPlacements Placements { get; } = new StampPlacements();
        internal int TileCount => _tiles.Count;
        internal int PlacedTiles => _sources == null ? _next : (_nextSource + _next) / 2;

        /// <summary>Places the next terrain.</summary>
        /// <returns>True when all terrains are placed.</returns>
        internal bool Step()
        {
            if (_sources != null)
            {
                if (_nextSource < _tiles.Count)
                {
                    _world.PlaceTile(_tiles[_nextSource], _sources, _pathClears, _textureModifiers, Placements, null,
                        _wait, _texturesCurrent);
                    _nextSource++;
                    return false;
                }
                // The second pass reads the placements of the first, so their readbacks must be done.
                if (!_sourcesRead)
                {
                    if (!_world.CompletePlacementReadbacks(Placements, _wait)) return false;
                    _sourcesRead = true;
                }
            }
            if (_next < _tiles.Count)
            {
                _world.PlaceTile(_tiles[_next], _modifiers, _pathClears, _textureModifiers, Placements, _fieldSources,
                    _wait, _texturesCurrent);
                _next++;
            }
            return _next >= _tiles.Count;
        }

        public void Dispose()
        {
        }
    }

    /// <summary>
    /// Placements of the object stamps of a stamp world: world transforms for each stamp, terrain and prototype index,
    /// as the GPU passes give them. Also the detail layers of the detail stamps: one byte for each detail texel, row = z.
    /// </summary>
    public sealed class StampPlacements
    {
        /// <summary>One placement in world space. The rotation is not normalized.</summary>
        public struct Placement
        {
            public Vector3 Position;
            public Quaternion Rotation;
            public Vector3 Scale;
        }

        // For each stamp and terrain: one list for each prototype index. A pruning stamp keeps all its candidates here,
        // so a newer evaluation of some terrains and the written result stay exact; the readers get the kept ones.
        private readonly Dictionary<LoogaObjectStamp, Dictionary<UnityEngine.Terrain, List<Placement>[]>> _stamps = new();
        // The kept placements of the pruning stamps (StampPruning): earlier pruning stamps prune later ones, so they are
        // computed together. Null after a change of the placements; the stamps, order and revisions they follow.
        private Dictionary<LoogaObjectStamp, Dictionary<UnityEngine.Terrain, List<Placement>[]>> _pruned;
        private readonly List<(LoogaObjectStamp Stamp, int Revision)> _prunedFrom = new();
        private readonly List<LoogaObjectStamp> _pruning = new();
        // The frame, revision count and stamp count of the last pruning order. A hierarchy move shows in the next frame.
        private (int Frame, int Revisions, int Stamps) _pruningOrderKey = (-1, -1, -1);
        private readonly Dictionary<UnityEngine.Terrain, Dictionary<int, byte[]>> _details = new();
        private readonly SortedSet<int> _detailLayers = new();

        /// <summary>The evaluated stamps.</summary>
        public IEnumerable<LoogaObjectStamp> Stamps => _stamps.Keys;

        /// <summary>The detail layer indices that detail stamps paint.</summary>
        public IEnumerable<int> DetailLayers => _detailLayers;

        /// <summary>Candidates with a prototype index outside the prototype list.</summary>
        public int RejectedCandidates { get; internal set; }

        public int Count
        {
            get
            {
                int count = 0;
                foreach (LoogaObjectStamp stamp in _stamps.Keys)
                {
                    foreach (List<Placement>[] lists in View(stamp).Values)
                    {
                        foreach (List<Placement> list in lists)
                        {
                            count += list.Count;
                        }
                    }
                }
                return count;
            }
        }

        /// <summary>True when the stamp has a placement of the prototype index on any terrain. It makes no list.</summary>
        internal bool Any(LoogaObjectStamp stamp, int prototype)
        {
            if (!TryView(stamp, out Dictionary<UnityEngine.Terrain, List<Placement>[]> terrains) || prototype < 0)
            {
                return false;
            }
            foreach (List<Placement>[] lists in terrains.Values)
            {
                if (prototype < lists.Length && lists[prototype].Count > 0) return true;
            }
            return false;
        }

        /// <summary>The placements of one stamp and prototype index on all terrains. Empty for an unknown stamp.</summary>
        public IReadOnlyList<Placement> Get(LoogaObjectStamp stamp, int prototype)
        {
            if (!TryView(stamp, out Dictionary<UnityEngine.Terrain, List<Placement>[]> terrains) || prototype < 0)
            {
                return Array.Empty<Placement>();
            }
            var placements = new List<Placement>();
            foreach (List<Placement>[] lists in terrains.Values)
            {
                if (prototype < lists.Length)
                {
                    placements.AddRange(lists[prototype]);
                }
            }
            return placements;
        }

        // Converts the placements of one stamp and prototype on all terrains into the list, in the order of Get. Get
        // makes a new list for each call.
        // The rise gives the height that the ground rises at a point, or is null. The placements take a share of it.
        internal void AddConverted(LoogaObjectStamp stamp, int prototype, Matrix4x4 worldToSet,
            List<InstanceSet.Placement> result, Func<float, float, float> rise = null, float share = 0f)
        {
            if (!TryView(stamp, out Dictionary<UnityEngine.Terrain, List<Placement>[]> terrains) || prototype < 0) return;
            foreach (List<Placement>[] lists in terrains.Values)
            {
                if (prototype >= lists.Length) continue;
                List<Placement> placements = lists[prototype];
                for (int index = 0; index < placements.Count; index++)
                {
                    Placement placement = placements[index];
                    if (rise != null && share > 0f)
                    {
                        placement.Position.y += share * rise(placement.Position.x, placement.Position.z);
                    }
                    if (TryConvert(worldToSet, placement, out InstanceSet.Placement converted))
                    {
                        result.Add(converted);
                    }
                }
            }
        }

        /// <summary>The placements of one stamp on one terrain, one list for each prototype index, or null.</summary>
        internal List<Placement>[] GetLists(LoogaObjectStamp stamp, UnityEngine.Terrain terrain)
        {
            return TryView(stamp, out Dictionary<UnityEngine.Terrain, List<Placement>[]> terrains) &&
                terrains.TryGetValue(terrain, out List<Placement>[] lists) ? lists : null;
        }

        /// <summary>
        /// All placements of one stamp on each terrain, also the ones that its pruning removes. Empty for an unknown
        /// stamp.
        /// </summary>
        internal IEnumerable<KeyValuePair<UnityEngine.Terrain, List<Placement>[]>> RawLists(LoogaObjectStamp stamp)
        {
            return _stamps.TryGetValue(stamp, out Dictionary<UnityEngine.Terrain, List<Placement>[]> terrains)
                ? terrains
                : Array.Empty<KeyValuePair<UnityEngine.Terrain, List<Placement>[]>>();
        }

        /// <summary>Sets all placements of one stamp on one terrain. The lists are shared, not copied.</summary>
        internal void SetLists(LoogaObjectStamp stamp, UnityEngine.Terrain terrain, List<Placement>[] lists)
        {
            Register(stamp);
            _stamps[stamp][terrain] = lists;
            _pruned = null;
        }

        /// <summary>The pruning stamps of the placements in stamp order.</summary>
        internal IReadOnlyList<LoogaObjectStamp> PruningStamps()
        {
            var stamps = new List<LoogaObjectStamp>();
            foreach (LoogaObjectStamp stamp in _stamps.Keys)
            {
                if (stamp && stamp.Prunes) stamps.Add(stamp);
            }
            stamps.Sort(StampPruning.CompareStampOrder);
            return stamps;
        }

        // The placements that the readers get: the kept placements of a pruning stamp, else all of them.
        private bool TryView(LoogaObjectStamp stamp, out Dictionary<UnityEngine.Terrain, List<Placement>[]> terrains)
        {
            if (!_stamps.TryGetValue(stamp, out terrains)) return false;
            terrains = View(stamp);
            return true;
        }

        private Dictionary<UnityEngine.Terrain, List<Placement>[]> View(LoogaObjectStamp stamp)
        {
            Dictionary<UnityEngine.Terrain, List<Placement>[]> all = _stamps[stamp];
            if (!stamp || !stamp.Prunes) return all;

            // A settings change of any pruning stamp, a stamp that starts or stops pruning and a new order prune again.
            var orderKey = (Time.frameCount, LoogaStampWorld.RevisionChanges, _stamps.Count);
            if (_pruningOrderKey != orderKey)
            {
                _pruning.Clear();
                _pruning.AddRange(PruningStamps());
                _pruningOrderKey = orderKey;
            }
            bool same = _pruned != null && _prunedFrom.Count == _pruning.Count;
            for (int i = 0; same && i < _pruning.Count; i++)
            {
                same = _prunedFrom[i].Stamp == _pruning[i] && _prunedFrom[i].Revision == _pruning[i].Revision;
            }
            if (!same)
            {
                using (StampSections.Measure(StampSection.ObjectPruning))
                {
                    _pruned = StampPruning.Prune(_pruning, pruning => _stamps[pruning]);
                }
                _prunedFrom.Clear();
                foreach (LoogaObjectStamp pruning in _pruning)
                {
                    _prunedFrom.Add((pruning, pruning.Revision));
                }
            }
            return _pruned.TryGetValue(stamp, out Dictionary<UnityEngine.Terrain, List<Placement>[]> kept) ? kept : all;
        }

        /// <summary>True when the stamp was evaluated, also when it has no placements.</summary>
        public bool Contains(LoogaObjectStamp stamp)
        {
            return _stamps.ContainsKey(stamp);
        }

        /// <summary>
        /// Gets the evaluated detail layer of one terrain: detail resolution^2 values from 0 to 255, row = z. False when
        /// no detail stamp of the layer touches the terrain.
        /// </summary>
        public bool TryGetDetailLayer(UnityEngine.Terrain terrain, int layer, out byte[] values)
        {
            values = null;
            return _details.TryGetValue(terrain, out Dictionary<int, byte[]> layers) &&
                layers.TryGetValue(layer, out values);
        }

        /// <summary>
        /// Converts a placement into instance set space. The rotation is
        /// normalized. A sheared result returns false.
        /// </summary>
        public static bool TryConvert(Matrix4x4 worldToSet, in Placement placement, out InstanceSet.Placement result)
        {
            Matrix4x4 matrix = worldToSet *
                Matrix4x4.TRS(placement.Position, Quaternion.Normalize(placement.Rotation), placement.Scale);
            Vector3 position = matrix.GetPosition();
            Quaternion rotation = matrix.rotation;
            Vector3 scale = matrix.lossyScale;
            Matrix4x4 rebuilt = Matrix4x4.TRS(position, rotation, scale);
            float tolerance = 0.0001f * Mathf.Max(1,
                Mathf.Max(Mathf.Max(Mathf.Abs(scale.x), Mathf.Abs(scale.y)), Mathf.Abs(scale.z)));
            result = default;
            for (int column = 0; column < 3; column++)
            {
                Vector4 difference = matrix.GetColumn(column) - rebuilt.GetColumn(column);
                if (difference.sqrMagnitude > tolerance * tolerance) return false;
            }
            result = new InstanceSet.Placement
            {
                Position = position,
                EulerAngles = rotation.eulerAngles,
                Scale = scale
            };
            return true;
        }

        /// <summary>Order of the placements in an entry: x, z, y, then the y angle.</summary>
        public static int Compare(InstanceSet.Placement a, InstanceSet.Placement b)
        {
            int order = a.Position.x.CompareTo(b.Position.x);
            if (order == 0) order = a.Position.z.CompareTo(b.Position.z);
            if (order == 0) order = a.Position.y.CompareTo(b.Position.y);
            if (order == 0) order = a.EulerAngles.y.CompareTo(b.EulerAngles.y);
            return order;
        }

        /// <summary>Adds a stamp without placements, so that a write clears its entries.</summary>
        internal void Register(LoogaObjectStamp stamp)
        {
            if (_stamps.ContainsKey(stamp)) return;
            _stamps.Add(stamp, new Dictionary<UnityEngine.Terrain, List<Placement>[]>());
            _pruned = null;
        }

        /// <summary>
        /// Replaces the results of some stamps on some terrains with a newer evaluation of these terrains. A stamp that
        /// the evaluation does not contain is removed: it is disabled or destroyed.
        /// </summary>
        /// <param name="details">True replaces the detail layers of the terrains and the painted layer list.</param>
        internal void Replace(StampPlacements evaluated, ICollection<UnityEngine.Terrain> terrains,
            IEnumerable<LoogaObjectStamp> stamps, bool details)
        {
            foreach (LoogaObjectStamp stamp in stamps)
            {
                if (!evaluated._stamps.TryGetValue(stamp,
                        out Dictionary<UnityEngine.Terrain, List<Placement>[]> evaluatedTerrains))
                {
                    if (_stamps.Remove(stamp)) _pruned = null;
                    continue;
                }
                if (!_stamps.TryGetValue(stamp, out Dictionary<UnityEngine.Terrain, List<Placement>[]> stored))
                {
                    stored = new Dictionary<UnityEngine.Terrain, List<Placement>[]>();
                    _stamps.Add(stamp, stored);
                    _pruned = null;
                }
                foreach (UnityEngine.Terrain terrain in terrains)
                {
                    stored.TryGetValue(terrain, out List<Placement>[] before);
                    evaluatedTerrains.TryGetValue(terrain, out List<Placement>[] after);
                    // The old lists stay when the placements are the same, so the pruning result stays too.
                    if (Same(before, after)) continue;
                    if (after == null) stored.Remove(terrain);
                    else stored[terrain] = after;
                    if (stamp && stamp.Prunes) _pruned = null;
                }
            }
            RejectedCandidates += evaluated.RejectedCandidates;
            if (!details) return;
            foreach (UnityEngine.Terrain terrain in terrains)
            {
                _details.Remove(terrain);
                if (evaluated._details.TryGetValue(terrain, out Dictionary<int, byte[]> layers))
                {
                    _details[terrain] = layers;
                }
            }
            // Layers that no stamp paints now stay in the list, so the next write clears their old details.
            _detailLayers.UnionWith(evaluated._detailLayers);
        }

        /// <summary>True when the stamp has a placement in a world XZ rectangle.</summary>
        internal bool HasPlacementIn(LoogaObjectStamp stamp, Rect region)
        {
            if (!TryView(stamp, out Dictionary<UnityEngine.Terrain, List<Placement>[]> terrains)) return false;
            foreach (List<Placement>[] lists in terrains.Values)
            {
                foreach (List<Placement> list in lists)
                {
                    foreach (Placement placement in list)
                    {
                        if (placement.Position.x >= region.xMin && placement.Position.x <= region.xMax &&
                            placement.Position.z >= region.yMin && placement.Position.z <= region.yMax) return true;
                    }
                }
            }
            return false;
        }

        /// <summary>
        /// A hash of the placements of one stamp and prototype index. The order of the placements does not change it.
        /// </summary>
        internal ulong Hash(LoogaObjectStamp stamp, int prototype)
        {
            ulong sum = 0;
            if (!TryView(stamp, out Dictionary<UnityEngine.Terrain, List<Placement>[]> terrains)) return sum;
            foreach (List<Placement>[] lists in terrains.Values)
            {
                if (prototype >= lists.Length) continue;
                List<Placement> placements = lists[prototype];
                for (int index = 0; index < placements.Count; index++)
                {
                    sum += Hash(placements[index]);
                }
            }
            return sum;
        }

        // Compares the placements of each prototype. A missing list is empty. The GPU gives the placements in any order.
        private static bool Same(List<Placement>[] a, List<Placement>[] b)
        {
            int count = Math.Max(a?.Length ?? 0, b?.Length ?? 0);
            for (int index = 0; index < count; index++)
            {
                List<Placement> first = a != null && index < a.Length ? a[index] : null;
                List<Placement> second = b != null && index < b.Length ? b[index] : null;
                int length = first?.Count ?? 0;
                if (length != (second?.Count ?? 0)) return false;
                if (length == 0) continue;
                ulong sum = 0;
                for (int item = 0; item < length; item++)
                {
                    sum += Hash(first[item]) - Hash(second[item]);
                }
                if (sum != 0) return false;
            }
            return true;
        }

        private static ulong Hash(in Placement placement)
        {
            ulong hash = 14695981039346656037UL;
            Mix(ref hash, placement.Position.x, placement.Position.y);
            Mix(ref hash, placement.Position.z, placement.Rotation.x);
            Mix(ref hash, placement.Rotation.y, placement.Rotation.z);
            Mix(ref hash, placement.Rotation.w, placement.Scale.x);
            Mix(ref hash, placement.Scale.y, placement.Scale.z);
            return hash;
        }

        private static void Mix(ref ulong hash, float a, float b)
        {
            hash ^= (uint)BitConverter.SingleToInt32Bits(a) | (ulong)(uint)BitConverter.SingleToInt32Bits(b) << 32;
            hash *= 0xff51afd7ed558ccdUL;
            hash ^= hash >> 32;
        }

        /// <summary>Removes the results of all stamps on some terrains.</summary>
        internal void Remove(IEnumerable<UnityEngine.Terrain> terrains)
        {
            foreach (UnityEngine.Terrain terrain in terrains)
            {
                foreach (Dictionary<UnityEngine.Terrain, List<Placement>[]> stored in _stamps.Values)
                {
                    stored.Remove(terrain);
                }
                _details.Remove(terrain);
            }
            _pruned = null;
        }

        internal void RegisterDetailLayer(int layer)
        {
            _detailLayers.Add(layer);
        }

        internal void SetDetailLayer(UnityEngine.Terrain terrain, int layer, byte[] values)
        {
            RegisterDetailLayer(layer);
            if (!_details.TryGetValue(terrain, out Dictionary<int, byte[]> layers))
            {
                layers = new Dictionary<int, byte[]>();
                _details.Add(terrain, layers);
            }
            layers[layer] = values;
        }

        internal void Add(LoogaObjectStamp stamp, UnityEngine.Terrain terrain, int prototype, Vector3 position,
            Quaternion rotation, Vector3 scale)
        {
            Register(stamp);
            Dictionary<UnityEngine.Terrain, List<Placement>[]> terrains = _stamps[stamp];
            if (!terrains.TryGetValue(terrain, out List<Placement>[] lists))
            {
                lists = new List<Placement>[stamp.Prototypes.Count];
                for (int i = 0; i < lists.Length; i++)
                {
                    lists[i] = new List<Placement>();
                }
                terrains.Add(terrain, lists);
            }
            lists[prototype].Add(new Placement { Position = position, Rotation = rotation, Scale = scale });
            _pruned = null;
        }

#if UNITY_EDITOR
        /// <summary>
        /// Writes the result to a file, for the next script domain or the next scene load. The stamps and terrains are
        /// written as the IDs that the caller gives them.
        /// </summary>
        /// <returns>False when a stamp or a terrain is destroyed: the result cannot be read back.</returns>
        internal bool Write(System.IO.BinaryWriter writer, Func<UnityEngine.Object, int> idOf)
        {
            writer.Write(RejectedCandidates);
            writer.Write(_stamps.Count);
            foreach (KeyValuePair<LoogaObjectStamp, Dictionary<UnityEngine.Terrain, List<Placement>[]>> stamp in _stamps)
            {
                if (!stamp.Key) return false;
                writer.Write(idOf(stamp.Key));
                writer.Write(stamp.Value.Count);
                foreach (KeyValuePair<UnityEngine.Terrain, List<Placement>[]> terrain in stamp.Value)
                {
                    if (!terrain.Key) return false;
                    writer.Write(idOf(terrain.Key));
                    writer.Write(terrain.Value.Length);
                    foreach (List<Placement> list in terrain.Value)
                    {
                        writer.Write(list.Count);
                        foreach (Placement placement in list)
                        {
                            WriteVector(writer, placement.Position);
                            writer.Write(placement.Rotation.x);
                            writer.Write(placement.Rotation.y);
                            writer.Write(placement.Rotation.z);
                            writer.Write(placement.Rotation.w);
                            WriteVector(writer, placement.Scale);
                        }
                    }
                }
            }
            writer.Write(_details.Count);
            foreach (KeyValuePair<UnityEngine.Terrain, Dictionary<int, byte[]>> terrain in _details)
            {
                if (!terrain.Key) return false;
                writer.Write(idOf(terrain.Key));
                writer.Write(terrain.Value.Count);
                foreach (KeyValuePair<int, byte[]> layer in terrain.Value)
                {
                    writer.Write(layer.Key);
                    writer.Write(layer.Value.Length);
                    writer.Write(layer.Value);
                }
            }
            writer.Write(_detailLayers.Count);
            foreach (int layer in _detailLayers)
            {
                writer.Write(layer);
            }
            return true;
        }

        /// <summary>
        /// Reads a result of <see cref="Write"/>. The caller finds the objects of the IDs. Null when a stamp or a terrain
        /// is missing.
        /// </summary>
        internal static StampPlacements Read(System.IO.BinaryReader reader, Func<int, UnityEngine.Object> find)
        {
            var placements = new StampPlacements { RejectedCandidates = reader.ReadInt32() };
            int stampCount = reader.ReadInt32();
            for (int s = 0; s < stampCount; s++)
            {
                // A stamp or terrain that was destroyed after the write stays in the result, as in a live result.
                var stamp = find(reader.ReadInt32()) as LoogaObjectStamp;
                if (stamp is null) return null;
                var terrains = new Dictionary<UnityEngine.Terrain, List<Placement>[]>();
                placements._stamps.Add(stamp, terrains);
                int terrainCount = reader.ReadInt32();
                for (int t = 0; t < terrainCount; t++)
                {
                    var terrain = find(reader.ReadInt32()) as UnityEngine.Terrain;
                    if (terrain is null) return null;
                    var lists = new List<Placement>[reader.ReadInt32()];
                    for (int l = 0; l < lists.Length; l++)
                    {
                        int count = reader.ReadInt32();
                        lists[l] = new List<Placement>(count);
                        for (int p = 0; p < count; p++)
                        {
                            lists[l].Add(new Placement
                            {
                                Position = ReadVector(reader),
                                Rotation = new Quaternion(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle(),
                                    reader.ReadSingle()),
                                Scale = ReadVector(reader)
                            });
                        }
                    }
                    terrains.Add(terrain, lists);
                }
            }
            int detailCount = reader.ReadInt32();
            for (int t = 0; t < detailCount; t++)
            {
                var terrain = find(reader.ReadInt32()) as UnityEngine.Terrain;
                if (terrain is null) return null;
                var layers = new Dictionary<int, byte[]>();
                placements._details.Add(terrain, layers);
                int layerCount = reader.ReadInt32();
                for (int l = 0; l < layerCount; l++)
                {
                    int layer = reader.ReadInt32();
                    layers.Add(layer, reader.ReadBytes(reader.ReadInt32()));
                }
            }
            int detailLayerCount = reader.ReadInt32();
            for (int l = 0; l < detailLayerCount; l++)
            {
                placements._detailLayers.Add(reader.ReadInt32());
            }
            return placements;
        }

        private static void WriteVector(System.IO.BinaryWriter writer, Vector3 value)
        {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
        }

        private static Vector3 ReadVector(System.IO.BinaryReader reader)
        {
            return new Vector3(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());
        }
#endif
    }

    /// <summary>Evaluated alphamaps of a stamp world: one texture for each four layers of each terrain.</summary>
    public sealed class StampAlphamaps : IDisposable
    {
        private readonly UnityEngine.Terrain[] _terrains;
        private readonly RenderTexture[][] _alphamaps;

        internal StampAlphamaps(UnityEngine.Terrain[] terrains, RenderTexture[][] alphamaps)
        {
            _terrains = terrains;
            _alphamaps = alphamaps;
        }

        public IReadOnlyList<UnityEngine.Terrain> Terrains => _terrains;

        /// <summary>The alphamap textures of one terrain, in the order of its alphamap textures.</summary>
        public IReadOnlyList<RenderTexture> GetAlphamaps(int terrain)
        {
            return _alphamaps[terrain];
        }

        /// <summary>Reads one alphamap from the GPU as RGBA bytes, row 0 at z = 0.</summary>
        public byte[] ReadAlphamap(int terrain, int alphamap)
        {
            RenderTexture texture = _alphamaps[terrain][alphamap];
            var buffer = new NativeArray<byte>(texture.width * texture.height * 4, Allocator.Persistent,
                NativeArrayOptions.UninitializedMemory);
            try
            {
                AsyncGPUReadbackRequest request = AsyncGPUReadback.RequestIntoNativeArray(ref buffer, texture, 0);
                request.WaitForCompletion();
                if (request.hasError)
                {
                    throw new InvalidOperationException("GPU readback failed for " + _terrains[terrain].name + ".");
                }
                return buffer.ToArray();
            }
            finally
            {
                buffer.Dispose();
            }
        }

        /// <summary>Copies the alphamaps into the terrains on the GPU. The CPU copies synchronize later.</summary>
        public void WriteToTerrains()
        {
            RenderTexture previous = RenderTexture.active;
            try
            {
                for (int i = 0; i < _terrains.Length; i++)
                {
                    RenderTexture[] alphamaps = _alphamaps[i];
                    if (TextureStampEvaluator.StoresPacked(_terrains[i], out LoogaTerrainSurfaceBinding binding))
                    {
                        LoogaStampWorld.WritePacked(binding, TextureStampEvaluator.WithCpuMips(alphamaps));
                        continue;
                    }
                    for (int m = 0; m < alphamaps.Length; m++)
                    {
                        RenderTexture.active = alphamaps[m];
                        _terrains[i].terrainData.CopyActiveRenderTextureToTexture(TerrainData.AlphamapTextureName, m,
                            new RectInt(0, 0, alphamaps[m].width, alphamaps[m].height), Vector2Int.zero, true);
                    }
                }
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        public void Dispose()
        {
            foreach (RenderTexture[] alphamaps in _alphamaps)
            {
                if (alphamaps == null) continue;
                foreach (RenderTexture alphamap in alphamaps)
                {
                    RenderTexture.ReleaseTemporary(alphamap);
                }
            }
        }
    }

    /// <summary>Evaluated heights of a stamp world: one 16-bit texture for each terrain.</summary>
    public sealed class StampHeights : IDisposable
    {
        private readonly UnityEngine.Terrain[] _terrains;
        private readonly RenderTexture[] _textures;
        private readonly bool _ownsTextures;
        private readonly ushort[][] _tiles;

        internal StampHeights(UnityEngine.Terrain[] terrains, RenderTexture[] textures, bool ownsTextures)
        {
            _terrains = terrains;
            _textures = textures;
            _ownsTextures = ownsTextures;
            _tiles = new ushort[terrains.Length][];
        }

        /// <summary>
        /// World height at a world XZ position: bilinear between the samples of the first tile that holds the position.
        /// Each tile is read from the GPU on its first use. Returns false outside the tiles.
        /// </summary>
        public bool TrySampleHeight(Vector2 world, out float height)
        {
            for (int index = 0; index < _terrains.Length; index++)
            {
                TerrainData data = _terrains[index].terrainData;
                Vector3 position = _terrains[index].GetPosition();
                Vector3 size = data.size;
                int resolution = _textures[index].width;
                float x = (world.x - position.x) / size.x * (resolution - 1);
                float z = (world.y - position.z) / size.z * (resolution - 1);
                if (x < 0f || z < 0f || x > resolution - 1 || z > resolution - 1) continue;

                _tiles[index] ??= ReadTile(index);
                ushort[] values = _tiles[index];
                int column = Mathf.Min((int)x, resolution - 2);
                int row = Mathf.Min((int)z, resolution - 2);
                float fx = x - column;
                float fz = z - row;
                int sample = row * resolution + column;
                float lower = Mathf.Lerp(values[sample], values[sample + 1], fx);
                float upper = Mathf.Lerp(values[sample + resolution], values[sample + resolution + 1], fx);
                height = position.y + Mathf.Lerp(lower, upper, fz) / 32766f * size.y;
                return true;
            }
            height = 0f;
            return false;
        }

        public IReadOnlyList<UnityEngine.Terrain> Terrains => _terrains;
        public IReadOnlyList<RenderTexture> Textures => _textures;

        /// <summary>
        /// Reads one tile from the GPU. Value 32766 is the full terrain height, like the 16-bit terrain heightmap.
        /// </summary>
        public ushort[] ReadTile(int index)
        {
            var values = new ushort[_textures[index].width * _textures[index].height];
            ReadTile(index, values);
            return values;
        }

        /// <summary>
        /// Reads one tile from the GPU into an array of width x height values, so a caller can reuse its arrays.
        /// </summary>
        public void ReadTile(int index, ushort[] values)
        {
            RenderTexture texture = _textures[index];
            if (values.Length != texture.width * texture.height)
            {
                throw new ArgumentException("The array must hold width x height values.", nameof(values));
            }
            var buffer = new NativeArray<ushort>(values.Length, Allocator.Persistent,
                NativeArrayOptions.UninitializedMemory);
            try
            {
                ReadTile(index, buffer);
                buffer.CopyTo(values);
            }
            finally
            {
                buffer.Dispose();
            }
        }

        /// <summary>
        /// Reads one tile from the GPU into a native array of width x height values. The caller owns the array.
        /// </summary>
        public void ReadTile(int index, NativeArray<ushort> values)
        {
            // The readback goes into a buffer of the caller. Unity's own readback buffers come from the frame
            // allocator, and many large reads in one frame can run out of memory.
            RenderTexture texture = _textures[index];
            if (values.Length != texture.width * texture.height)
            {
                throw new ArgumentException("The array must hold width x height values.", nameof(values));
            }
            AsyncGPUReadbackRequest request = AsyncGPUReadback.RequestIntoNativeArray(ref values, texture, 0);
            request.WaitForCompletion();
            if (request.hasError)
            {
                throw new InvalidOperationException("GPU readback failed for " + _terrains[index].name + ".");
            }
        }

        /// <summary>Copies the heights into the terrains and synchronizes the CPU heightmaps.</summary>
        public void WriteToTerrains()
        {
            RenderTexture previous = RenderTexture.active;
            try
            {
                for (int i = 0; i < _terrains.Length; i++)
                {
                    TerrainData data = _terrains[i].terrainData;
                    int resolution = data.heightmapResolution;
                    RenderTexture.active = _textures[i];
                    data.CopyActiveRenderTextureToHeightmap(new RectInt(0, 0, resolution, resolution),
                        Vector2Int.zero, TerrainHeightmapSyncControl.HeightAndLod);
                }
            }
            finally
            {
                RenderTexture.active = previous;
            }
        }

        public void Dispose()
        {
            if (!_ownsTextures) return;
            foreach (RenderTexture texture in _textures)
            {
                if (!texture) continue;
                texture.Release();
                UnityEngine.Object.DestroyImmediate(texture);
            }
        }
    }
}
