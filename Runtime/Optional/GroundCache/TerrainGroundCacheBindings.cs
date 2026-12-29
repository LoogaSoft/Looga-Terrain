using System;
using UnityEngine;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain
{
    /// <summary>Shares terrain RVT atlases with vegetation through one compact address buffer. Missing data uses direct ground sampling.</summary>
    [ExecuteAlways, DisallowMultipleComponent]
    public sealed class TerrainGroundCacheBindings : MonoBehaviour
    {
        public const int MaxBoundSources = 16;

        [SerializeField] private TerrainVirtualTexture[] _sources = Array.Empty<TerrainVirtualTexture>();
        [Tooltip("On: the sources are a pool of any size, and the sixteen terrains nearest to the anchor camera are " +
            "bound. The anchor is the Scene view camera in edit mode and the main camera in play mode. " +
            "Off: at most sixteen sources, all bound.")]
        [SerializeField] private bool _followCamera;
        private static TerrainGroundCacheBindings _owner;
        // Bound sources by slot when following the camera. A source keeps its slot while it stays in the set, so only
        // the slots of new sources rewrite their page table range.
        private readonly TerrainVirtualTexture[] _active = new TerrainVirtualTexture[MaxBoundSources];
        private readonly float[] _distances = new float[MaxBoundSources];
        private readonly TerrainVirtualTexture[] _nearest = new TerrainVirtualTexture[MaxBoundSources];
        private readonly Vector4[] _regions = new Vector4[16];
        private readonly Vector4[] _slots = new Vector4[16];
        private readonly long[] _revisions = new long[16];
        private readonly TerrainVirtualTexture[] _bound = new TerrainVirtualTexture[16];
        private GraphicsBuffer _table;
        // Copy of the table. A script reload makes a new one, so it must not save this one.
        [NonSerialized] private uint[] _addresses;
        private object _identity;
        /// <summary>Current configuration failure, or null.</summary>
        public string Diagnostic { get; private set; }
        private void OnEnable()
        {
            if (_owner && _owner != this)
            {
                Diagnostic = "Only one ground cache binding set can be active.";
                return;
            }
            _owner = this;
            RenderPipelineManager.beginCameraRendering += BeforeCamera;
            TerrainVirtualTexture.GroundCachesUpdated += Publish;
            TerrainVirtualTexture.GroundCacheInvalidated += Suspend;
        }
        private void OnDisable()
        {
            RenderPipelineManager.beginCameraRendering -= BeforeCamera;
            TerrainVirtualTexture.GroundCachesUpdated -= Publish;
            TerrainVirtualTexture.GroundCacheInvalidated -= Suspend;
            if (_owner != this) return;
            Suspend();
            _owner = null;
            Shader.SetGlobalBuffer("_LoogaGroundCacheTable", (GraphicsBuffer)null);
            Shader.SetGlobalTexture("_LoogaGroundCacheAlbedo", null);
            Shader.SetGlobalTexture("_LoogaGroundCacheNormal", null);
            Shader.SetGlobalTexture("_LoogaGroundCacheEmission", null);
            _table?.Dispose();
            _table = null;
            _identity = null;
            _addresses = null;
        }
        private void Suspend()
        {
            Shader.DisableKeyword("LOOGA_GROUND_CACHE");
            Shader.SetGlobalInt("_LoogaGroundCacheCount", 0);
        }
        /// <summary>Assign up to sixteen terrains from one shared cache. Other cache identities use direct ground fallback.</summary>
        public void Configure(TerrainVirtualTexture[] sources) => Configure(sources, false);

        /// <summary>
        /// Assign the source terrains. With <paramref name="followCamera"/> the list is a pool of any size and the
        /// sixteen terrains nearest to the anchor camera are bound; without it the list holds at most sixteen.
        /// </summary>
        public void Configure(TerrainVirtualTexture[] sources, bool followCamera)
        {
            if (sources == null || (!followCamera && sources.Length > MaxBoundSources))
            {
                throw new ArgumentException("Assign up to sixteen source terrains, or follow the camera.");
            }
            _sources = (TerrainVirtualTexture[])sources.Clone();
            _followCamera = followCamera;
            Array.Clear(_active, 0, _active.Length);
            Array.Clear(_bound, 0, _bound.Length);
        }

        public bool FollowCamera => _followCamera;

        private void BeforeCamera(ScriptableRenderContext context, Camera camera)
        {
            if (_followCamera && IsAnchor(camera)) SelectNearest(camera.transform.position);
            Publish();
        }

        // One camera decides the bound set, so two cameras in one frame do not rewrite the table in turn. Before the
        // first selection any scene or game camera selects.
        private bool IsAnchor(Camera camera)
        {
            if (camera.cameraType != CameraType.Game && camera.cameraType != CameraType.SceneView) return false;
            if (Array.TrueForAll(_active, source => !source)) return true;
            return Application.isPlaying ? camera == Camera.main : camera.cameraType == CameraType.SceneView;
        }

        // Binds the sixteen sources nearest to the position (distance to the terrain rectangle in XZ).
        private void SelectNearest(Vector3 position)
        {
            int found = 0;
            foreach (TerrainVirtualTexture source in _sources)
            {
                if (!source || !source.TryGetComponent(out UnityEngine.Terrain terrain) || !terrain.terrainData) continue;
                Vector3 origin = terrain.transform.position;
                Vector3 size = terrain.terrainData.size;
                float dx = Mathf.Max(0f, Mathf.Max(origin.x - position.x, position.x - (origin.x + size.x)));
                float dz = Mathf.Max(0f, Mathf.Max(origin.z - position.z, position.z - (origin.z + size.z)));
                float distance = dx * dx + dz * dz;
                // Insertion into the short sorted list of the nearest sources.
                int index = found < MaxBoundSources ? found++ : MaxBoundSources;
                if (index == MaxBoundSources && distance >= _distances[MaxBoundSources - 1]) continue;
                if (index == MaxBoundSources) index = MaxBoundSources - 1;
                while (index > 0 && _distances[index - 1] > distance)
                {
                    _distances[index] = _distances[index - 1];
                    _nearest[index] = _nearest[index - 1];
                    index--;
                }
                _distances[index] = distance;
                _nearest[index] = source;
            }
            // Keep the slots of sources that stay; put new sources into the free slots.
            for (int slot = 0; slot < MaxBoundSources; slot++)
            {
                if (_active[slot] && Array.IndexOf(_nearest, _active[slot], 0, found) < 0) _active[slot] = null;
            }
            for (int i = 0; i < found; i++)
            {
                if (Array.IndexOf(_active, _nearest[i]) >= 0) continue;
                int free = Array.FindIndex(_active, source => !source);
                if (free >= 0) _active[free] = _nearest[i];
            }
            Array.Clear(_nearest, 0, _nearest.Length);
        }
        /// <summary>Update changed lookup ranges only. Existing surface atlases remain owned by the terrain cache.</summary>
        public void Publish()
        {
            if (_owner != this) return;
            object identity = null;
            int stride = 0;
            TerrainVirtualTexture primary = null;
            TerrainVirtualTexture[] sources = _followCamera ? _active : _sources;
            if (sources == null || sources.Length > MaxBoundSources)
            {
                Diagnostic = "Assign zero to sixteen source terrains, or follow the camera.";
                Suspend();
                return;
            }
            int count = sources.Length;
            for (int i = 0; i < count; i++)
            {
                if (sources[i] && sources[i].TryGetGroundCache(out identity, out stride, out _))
                {
                    primary = sources[i];
                    break;
                }
            }
            if (!primary)
            {
                Suspend();
                return;
            }
            int capacity = checked(stride * count);
            if (_table == null || _table.count != capacity || !ReferenceEquals(identity, _identity))
            {
                Suspend();
                Shader.SetGlobalBuffer("_LoogaGroundCacheTable", (GraphicsBuffer)null);
                _table?.Dispose();
                _addresses = new uint[capacity];
                _table = new GraphicsBuffer(GraphicsBuffer.Target.Structured, capacity, 4);
                _table.SetData(_addresses);
                _identity = identity;
                Array.Clear(_bound, 0, _bound.Length);
            }
            Diagnostic = null;
            for (int i = 0; i < count; i++)
            {
                _slots[i] = Vector4.zero;
                var source = sources[i];
                if (!source || !source.TryGetGroundCache(out object cache, out int entries, out long revision)) continue;
                if (!ReferenceEquals(identity, cache) || entries != stride)
                {
                    Diagnostic = "Sources from another cache use direct ground fallback. Share one settings asset for cached ground blending.";
                    continue;
                }
                var terrain = source.GetComponent<UnityEngine.Terrain>();
                if (!terrain || !terrain.terrainData) continue;
                if (terrain.transform.rotation != Quaternion.identity || terrain.transform.lossyScale != Vector3.one)
                {
                    Diagnostic = "Cached ground surfaces require unrotated, unscaled terrain transforms.";
                    continue;
                }
                if (_bound[i] != source || _revisions[i] != revision)
                {
                    source.CopyGroundPageTable(_addresses, i * stride);
                    _table.SetData(_addresses, i * stride, i * stride, stride);
                    _bound[i] = source;
                    _revisions[i] = revision;
                }
                Vector3 origin = terrain.transform.position;
                Vector3 size = terrain.terrainData.size;
                _regions[i] = new Vector4(origin.x, origin.z, size.x, size.z);
                _slots[i] = new Vector4(1, i * stride, stride, source.GroundNormalsAreWorldSpace ? 1 : 0);
            }
            Shader.SetGlobalVector("_LoogaGroundCacheInfo", primary.BindGroundCacheTextures());
            Shader.SetGlobalVectorArray("_LoogaGroundCacheRegions", _regions);
            Shader.SetGlobalVectorArray("_LoogaGroundCacheSlots", _slots);
            Shader.SetGlobalBuffer("_LoogaGroundCacheTable", _table);
            Shader.SetGlobalInt("_LoogaGroundCacheCount", count);
            Shader.EnableKeyword("LOOGA_GROUND_CACHE");
        }
    }
}
