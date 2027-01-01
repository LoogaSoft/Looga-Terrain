using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using LoogaSoft.NativeMemory;
using LoogaSoft.Terrain.Geology;
using Unity.Collections;
using UnityEngine;
using UnityEngine.Experimental.Rendering;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Makes the falloff mask of a stamp from the kit rocks of the scene, for example a texture stamp that paints gravel
    /// around the rocks, or a clear stamp that thins the grass near them. The mask follows the rocks: each kit wall and
    /// kit formation that builds again updates the mask near it. Taller rock gets a wider band.
    /// </summary>
    /// <remarks>
    /// Editor only. The mask is not saved. The stamp box covers all kit rocks and changes only when a rock leaves it. The
    /// stamp changes no heights, so it does not make the rocks build again.
    /// </remarks>
    [ExecuteAlways]
    [AddComponentMenu("Looga/Stamps/Rock Ground")]
    [RequireComponent(typeof(LoogaStampTextureSource))]
    [DisallowMultipleComponent]
    public sealed class LoogaRockGround : MonoBehaviour
#if UNITY_EDITOR
        , ILiveWork
#endif
    {
        [Tooltip("Use only the rocks of these cliff walls and rock formations. Empty = all kit rocks of the scene.")]
        [SerializeField] private List<MonoBehaviour> _rockSources = new();
        [Tooltip("Width of the band on the ground at low rock and at tall rock, in meters.")]
        [SerializeField] private Vector2 _width = new(3f, 9f);
#pragma warning disable 0414 // Only the editor reads them.
        [Tooltip("Height of the rock above the ground at which the band has its full width, in meters.")]
        [SerializeField, Min(1f)] private float _tallRock = 25f;
        [Tooltip("Share of the band with the full weight. The weight falls to zero over the rest.")]
        [SerializeField, Range(0f, 1f)] private float _core = 0.3f;
        [Tooltip("Change of the width along the rock. 0 = constant, 1 = from 0 to twice the width.")]
        [SerializeField, Range(0f, 1f)] private float _variation = 0.5f;
        [Tooltip("Typical length of the width change, in meters.")]
        [SerializeField, Min(1f)] private float _variationSize = 14f;
#pragma warning restore 0414
        [Tooltip("Width factor where the ground rises away from the rock (x, uphill side) and where it falls away from it " +
                 "(y, downhill side). 1 = the slope does not change the width.")]
        [SerializeField] private Vector2 _slopeWidth = new(0.45f, 2.2f);
#pragma warning disable 0414 // Only the editor reads them.
        [Tooltip("Slope of the ground in degrees at which the slope width factors are full.")]
        [SerializeField, Range(5f, 60f)] private float _fullSlope = 28f;
        [Tooltip("Size of a mask texel, in meters.")]
        [SerializeField, Range(0.5f, 4f)] private float _texelSize = 2f;
#pragma warning restore 0414

#if UNITY_EDITOR
        private const float BoxStep = 64f;
        // The box shrinks when it is larger than needed by this factor.
        private const float LargestBox = 1.3f;
        private const int MaximumTexels = 4096;
        // Seconds without a rock change before the mask updates.
        private const double Settle = 1.0;
        // Most seconds that the first build of a loaded mask waits for complete heights.
        private const double FirstWait = 120.0;

        // The footprints of the outputs on the current grid. An output that builds again is a new output.
        private readonly Dictionary<RockKitOutput, RockGroundMask.Rocks> _rocks = new();
        private RockGroundMask.Grid _grid;
        // Ground heights of the mask texels without the raised ground. Native memory: a script array of this size made the
        // script heap grow, and a script reload saved and restored it.
        private NativeArray<float> _heights;
        // Area whose heights changed since the last build.
        private Rect? _changedHeights;
        private LoogaStampWorld _world;
        // Survives a script reload with the private fields, so an unchanged mask updates no terrain.
        private StampMask _mask;
        private TerrainHeightSampler _ground;
        private Task<LoogaArray<byte>> _task;
        private Rect? _refresh;
        private bool _queued;
        private double _due;
        // True after the first build of this domain or scene load.
        private bool _built;
        private double _firstDue;
        // The inputs of the mask: the settings, the stamp code and the rocks. It survives a script reload with the private
        // fields, and the mask file keeps it. The first build of a load is not needed when its inputs are the same and no
        // heights changed.
        private string _builtKey;
        [NonSerialized] private string _buildKey;

        string ILiveWork.WorkName => LiveWork.RockGround;

        bool ILiveWork.HasPendingWork => _queued || _task != null || _ground != null;

        #region Built-in
        private void OnEnable()
        {
            if (Application.isPlaying) return;
            _world = GetComponentInParent<LoogaStampWorld>(true);
            // A second OnEnable without OnDisable must not add second handlers, which OnDisable would leave behind.
            if (_world) _world.HeightsUpdated -= OnHeightsUpdated;
            if (_world) _world.HeightsUpdated += OnHeightsUpdated;
            RockKitOutput.OutputsChanged -= Queue;
            RockKitOutput.OutputsChanged += Queue;
            UnityEditor.EditorApplication.update -= Tick;
            UnityEditor.EditorApplication.update += Tick;
            LiveWork.Add(this);
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved -= OnSceneSaved;
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved += OnSceneSaved;
            if (!_mask) Load();
            _firstDue = UnityEditor.EditorApplication.timeSinceStartup + (_mask ? FirstWait : 0.0);
            Queue();
        }

        private void OnDisable()
        {
            UnityEditor.SceneManagement.EditorSceneManager.sceneSaved -= OnSceneSaved;
            if (_world) _world.HeightsUpdated -= OnHeightsUpdated;
            _world = null;
            RockKitOutput.OutputsChanged -= Queue;
            UnityEditor.EditorApplication.update -= Tick;
            LiveWork.Remove(this);
            Cancel();
            _rocks.Clear();
            ReleaseGrid();
            _built = false;
        }

        private void OnDestroy()
        {
            Cancel();
            ReleaseGrid();
            if (_mask && !Application.isPlaying) DestroyImmediate(_mask);
        }

        private void OnValidate()
        {
            _width = new Vector2(Mathf.Max(0.5f, _width.x), Mathf.Max(0.5f, _width.y));
            _slopeWidth = new Vector2(Mathf.Clamp(_slopeWidth.x, 0f, 5f), Mathf.Clamp(_slopeWidth.y, 0f, 5f));
            Queue();
        }
        #endregion

        #region Load
        private const int FileFormat = 2;
        // The file is read and written in parts of this size, so no script array has all texels.
        private const int FilePart = 1 << 16;

        private static Hash128 FileKey => Hash128.Compute("Rock ground " + FileFormat);

        private string FilePath => System.IO.Path.ChangeExtension(GeneratedMeshCache.PathOf(this), ".rocks");

        private void OnSceneSaved(UnityEngine.SceneManagement.Scene scene)
        {
            if (scene != gameObject.scene || !_mask || ((ILiveWork)this).HasPendingWork) return;
            var texels = new LoogaArray<byte>("Rock ground file");
            texels.Resize(_mask.Pixels.Length);
            _mask.Pixels.AsReadOnlySpan().CopyTo(texels.AsSpan());
            string inputs = _builtKey ?? string.Empty;
            int width = _mask.Width;
            int height = _mask.Height;
            Vector3 position = transform.position;
            Vector3 size = transform.lossyScale;
            GeneratedMeshCache.WriteFile(FilePath, FileKey, writer =>
            {
                WriteVector(writer, position);
                WriteVector(writer, size);
                writer.Write(inputs);
                writer.Write(width);
                writer.Write(height);
                WriteTexels(writer, texels.AsSpan());
                texels.Dispose();
            });
        }

        // Shows the mask of the last save until the first build, so the stamp of a loaded scene has its mask at once. The
        // build updates the terrain only where its mask differs.
        private void Load()
        {
            try
            {
                using System.IO.BinaryReader reader = GeneratedMeshCache.OpenFile(FilePath, FileKey);
                if (reader == null || !ReadVector(reader).Equals(transform.position) ||
                    !ReadVector(reader).Equals(transform.lossyScale)) return;
                string inputs = reader.ReadString();
                int width = reader.ReadInt32();
                int height = reader.ReadInt32();
                using var texels = new LoogaArray<byte>("Rock ground file");
                texels.Resize(width * height);
                if (!ReadTexels(reader, texels.AsSpan())) return;
                CreateMask(width, height);
                SetTexels(texels.AsSpan());
                GetComponent<LoogaStampTextureSource>().SetFalloffMask(_mask);
                _builtKey = inputs.Length > 0 ? inputs : null;
            }
            catch (System.IO.IOException)
            {
                // The file only saves time: the first build makes the mask.
            }
        }

        private static void WriteTexels(System.IO.BinaryWriter writer, ReadOnlySpan<byte> texels)
        {
            var part = new byte[FilePart];
            for (int start = 0; start < texels.Length; start += FilePart)
            {
                int count = Mathf.Min(FilePart, texels.Length - start);
                texels.Slice(start, count).CopyTo(part);
                writer.Write(part, 0, count);
            }
        }

        // Returns false when the file is too short.
        private static bool ReadTexels(System.IO.BinaryReader reader, Span<byte> texels)
        {
            var part = new byte[FilePart];
            for (int start = 0; start < texels.Length; start += FilePart)
            {
                int count = Mathf.Min(FilePart, texels.Length - start);
                if (!GeneratedMeshCache.ReadAll(reader, part, count)) return false;
                part.AsSpan(0, count).CopyTo(texels.Slice(start));
            }
            return true;
        }

        private static void WriteVector(System.IO.BinaryWriter writer, Vector3 value)
        {
            writer.Write(value.x);
            writer.Write(value.y);
            writer.Write(value.z);
        }

        private static Vector3 ReadVector(System.IO.BinaryReader reader) =>
            new(reader.ReadSingle(), reader.ReadSingle(), reader.ReadSingle());

        private void CreateMask(int width, int height)
        {
            if (_mask) DestroyImmediate(_mask);
            _mask = StampMask.Create("Rock ground (live)", width, height, GraphicsFormat.R8_UNorm, mips: true);
        }
        #endregion

        private void Queue()
        {
            _queued = true;
            _due = UnityEditor.EditorApplication.timeSinceStartup + Settle;
        }

        private void OnHeightsUpdated(Rect region)
        {
            _changedHeights = Union(_changedHeights, region);
            Queue();
        }

        private void Tick()
        {
            // A scene close can destroy the component without OnDisable for every subscription.
            if (!this)
            {
                UnityEditor.EditorApplication.update -= Tick;
                Cancel();
                ReleaseGrid();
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
            if (!_queued || UnityEditor.EditorApplication.timeSinceStartup < _due || LoogaCliffWall.KitBuildsRunning) return;
            // A build on incomplete heights would change a loaded mask and the terrain.
            if (!_built && !TerrainBaseHeights.AreSettled && UnityEditor.EditorApplication.timeSinceStartup < _firstDue)
            {
                _due = UnityEditor.EditorApplication.timeSinceStartup + Settle;
                return;
            }
            _queued = false;
            Begin();
        }

        // Finds the box and the rocks that changed, and starts the reads of the ground heights.
        private void Begin()
        {
            var current = new HashSet<RockKitOutput>();
            Rect? area = null;
            foreach (RockKitOutput output in RockKitOutput.Outputs)
            {
                if (output.Count == 0 || !Uses(output.Owner)) continue;
                current.Add(output);
                area = Union(area, Flat(output.Bounds));
            }
            // The stamp waits without a mask, for example while the walls of a new scene load.
            if (!area.HasValue) return;

            _buildKey = InputKey(current);
            if (!_built && _mask && !_changedHeights.HasValue && _buildKey == _builtKey)
            {
                // The kept mask has these inputs. The next change reads all rocks again, on a new grid.
                _built = true;
                _rocks.Clear();
                ReleaseGrid();
                return;
            }

            RockGroundMask.Grid grid = GridFor(area.Value);
            if (!grid.Equals(_grid))
            {
                _rocks.Clear();
                ReleaseGrid();
                _grid = grid;
                _heights = new NativeArray<float>(grid.Width * grid.Depth, Allocator.Persistent);
            }
            foreach (RockKitOutput output in new List<RockKitOutput>(_rocks.Keys))
            {
                if (!current.Contains(output)) _rocks.Remove(output);
            }
            Rect? read = null;
            foreach (RockKitOutput output in current)
            {
                Rect rect = Flat(output.Bounds);
                bool changed = _changedHeights.HasValue && _changedHeights.Value.Overlaps(rect);
                if (!changed && _rocks.TryGetValue(output, out RockGroundMask.Rocks known) && known.Seeds != null) continue;
                _rocks[output] = RockGroundMask.Copy(output);
                read = Union(read, Grow(rect, CreateBand().Reach));
            }
            if (_changedHeights.HasValue)
            {
                Rect box = new(_grid.Start, new Vector2(_grid.Width, _grid.Depth) * _grid.Texel);
                if (_changedHeights.Value.Overlaps(box)) read = Union(read, Intersect(_changedHeights.Value, box));
                _changedHeights = null;
            }
            _refresh = read;
            if (read.HasValue)
            {
                // The build reads the texels that touch the area, so their centres can be outside it. There the sampler has
                // only a coarse terrain below the map, and a texel would get its height.
                _ground = new TerrainHeightSampler(Grow(read.Value, 2f * _grid.Texel));
                return;
            }
            StartTask();
        }

        private bool Uses(Component owner)
        {
            if (!owner || owner.gameObject.scene != gameObject.scene) return false;
            return _rockSources.Count == 0 || (owner is MonoBehaviour source && _rockSources.Contains(source));
        }

        private void StartTask()
        {
            try
            {
                _ground?.WaitForReads();
            }
            catch (InvalidOperationException)
            {
                // The terrain is in a change. The next update reads it again.
                Cancel();
                if (_refresh.HasValue) _changedHeights = Union(_changedHeights, _refresh.Value);
                Queue();
                return;
            }
            TerrainHeightSampler ground = _ground;
            var all = new List<RockGroundMask.Rocks>(_rocks.Values);
            RockGroundMask.Grid grid = _grid;
            RockGroundMask.Band band = CreateBand();
            NativeArray<float> heights = _heights;
            Rect? refresh = _refresh;
            _task = Task.Run(() => RockGroundMask.Build(all, grid, band, heights, refresh, ground));
        }

        private RockGroundMask.Band CreateBand() => new()
        {
            Width = _width, TallRock = _tallRock, Core = _core, Variation = _variation, VariationSize = _variationSize,
            SlopeWidth = _slopeWidth, FullSlope = Mathf.Tan(_fullSlope * Mathf.Deg2Rad)
        };

        private void Finish()
        {
            Task<LoogaArray<byte>> task = _task;
            _task = null;
            _ground?.Dispose();
            _ground = null;
            if (task.IsFaulted)
            {
                Debug.LogException(task.Exception, this);
                return;
            }
            using LoogaArray<byte> texels = task.Result;
            // The rocks changed while the worker ran. The next update has all of them.
            if (_queued) return;
            _built = true;
            _builtKey = _buildKey;
            Apply(texels.AsSpan());
        }

        private string InputKey(HashSet<RockKitOutput> outputs)
        {
            var shapes = new List<ulong>();
            foreach (RockKitOutput output in outputs) shapes.Add(output.ShapeHash());
            shapes.Sort();
            var key = new Hash128();
            key.Append(GeneratedReloadHandover.StampCodeVersion);
            key.Append(string.Join(",", _width.x, _width.y, _tallRock, _core, _variation, _variationSize, _slopeWidth.x,
                _slopeWidth.y, _fullSlope, _texelSize));
            foreach (ulong shape in shapes) key.Append(shape.ToString());
            return key.ToString();
        }

        // The worker reads the ground copy, so it must stop before the copy is released.
        private void Cancel()
        {
            try
            {
                _task?.Result.Dispose();
            }
            catch (AggregateException)
            {
                // The result is not used.
            }
            _task = null;
            _ground?.Dispose();
            _ground = null;
        }

        // The next build makes a new grid. No worker may run.
        private void ReleaseGrid()
        {
            if (_heights.IsCreated) _heights.Dispose();
            _heights = default;
            _grid = default;
        }

        private void Apply(ReadOnlySpan<byte> texels)
        {
            var source = GetComponent<LoogaStampTextureSource>();
            bool moved = Place();
            if (moved || !_mask || _mask.Width != _grid.Width || _mask.Height != _grid.Depth ||
                source.FalloffSource != _mask)
            {
                CreateMask(_grid.Width, _grid.Depth);
                SetTexels(texels);
                source.SetFalloffMask(_mask);
                return;
            }
            if (!RockGroundMask.Changed(_mask.Pixels.AsReadOnlySpan(), texels, _grid, out Rect region)) return;
            SetTexels(texels);
            source.SetFalloffMask(_mask, region);
        }

        private void SetTexels(ReadOnlySpan<byte> texels)
        {
            texels.CopyTo(_mask.Pixels.AsSpan());
            _mask.MarkChanged();
        }

        #region Grid
        // The box of the stamp, or a new box when a rock is outside it or it is too large.
        private RockGroundMask.Grid GridFor(Rect area)
        {
            float margin = CreateBand().Reach + 2f * _texelSize;
            Rect need = Rect.MinMaxRect(area.xMin - margin, area.yMin - margin, area.xMax + margin, area.yMax + margin);
            Vector3 center = transform.position;
            Vector3 size = transform.lossyScale;
            var box = new Rect(center.x - size.x * 0.5f, center.z - size.z * 0.5f, size.x, size.z);
            bool holds = box.xMin <= need.xMin && box.yMin <= need.yMin && box.xMax >= need.xMax && box.yMax >= need.yMax;
            if (!holds || box.width * box.height > need.width * need.height * LargestBox)
            {
                box = Rect.MinMaxRect(Mathf.Floor(need.xMin / BoxStep) * BoxStep,
                    Mathf.Floor(need.yMin / BoxStep) * BoxStep, Mathf.Ceil(need.xMax / BoxStep) * BoxStep,
                    Mathf.Ceil(need.yMax / BoxStep) * BoxStep);
            }
            float texel = Mathf.Max(_texelSize, Mathf.Max(box.width, box.height) / MaximumTexels);
            return new RockGroundMask.Grid
            {
                Start = box.min,
                Texel = texel,
                Width = Mathf.Max(1, Mathf.RoundToInt(box.width / texel)),
                Depth = Mathf.Max(1, Mathf.RoundToInt(box.height / texel))
            };
        }

        // Moves the stamp to the grid. Returns true when it moved. The box follows the rocks, so it does not mark the scene
        // as changed, for example while the rocks of a scene load.
        private bool Place()
        {
            var size = new Vector2(_grid.Width * _grid.Texel, _grid.Depth * _grid.Texel);
            Vector3 parent = transform.parent ? transform.parent.lossyScale : Vector3.one;
            var position = new Vector3(_grid.Start.x + size.x * 0.5f, 0f, _grid.Start.y + size.y * 0.5f);
            var scale = new Vector3(size.x / parent.x, 1f / parent.y, size.y / parent.z);
            if (transform.position.Equals(position) && transform.rotation == Quaternion.identity &&
                transform.localScale.Equals(scale)) return false;

            transform.SetPositionAndRotation(position, Quaternion.identity);
            transform.localScale = scale;
            return true;
        }

        private static Rect Flat(Bounds bounds) =>
            Rect.MinMaxRect(bounds.min.x, bounds.min.z, bounds.max.x, bounds.max.z);

        private static Rect Grow(Rect rect, float amount) =>
            Rect.MinMaxRect(rect.xMin - amount, rect.yMin - amount, rect.xMax + amount, rect.yMax + amount);

        private static Rect Intersect(Rect a, Rect b) => Rect.MinMaxRect(Mathf.Max(a.xMin, b.xMin),
            Mathf.Max(a.yMin, b.yMin), Mathf.Min(a.xMax, b.xMax), Mathf.Min(a.yMax, b.yMax));

        private static Rect Union(Rect? a, Rect b) => !a.HasValue
            ? b
            : Rect.MinMaxRect(Mathf.Min(a.Value.xMin, b.xMin), Mathf.Min(a.Value.yMin, b.yMin),
                Mathf.Max(a.Value.xMax, b.xMax), Mathf.Max(a.Value.yMax, b.yMax));
        #endregion
#endif
    }
}
