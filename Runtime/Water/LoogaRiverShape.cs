using System.Collections.Generic;
using LoogaSoft.Terrain.Stamps;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Water
{
    /// <summary>
    /// Shapes a river from a drawn centre line. A <see cref="RiverProfile"/> gives the water level in pools and drops
    /// (riffles, steps, cascades and falls), the width, the depth and the bank height. The component writes the river
    /// spline of a <see cref="LoogaWaterBody"/> and the splines of two <see cref="LoogaSplinePath"/> stamps: a floor
    /// stamp (Max) that raises the banks to the bank height, and a bed stamp (Min) that cuts the channel.
    /// </summary>
    /// <remarks>
    /// Put the floor stamp before the bed stamp in the stamp order. The centre line sets the plan only. Its heights are
    /// not used. The valley widths come from the terrain when Read Valley runs, and narrow reaches get more of the drop.
    /// </remarks>
    [AddComponentMenu("Looga/Water/River Shape")]
    public sealed class LoogaRiverShape : MonoBehaviour
    {
        [Header("Centre Line")]
        [Tooltip("Drawn centre line of the river, from the source to the mouth. Only the plan is used.")]
        [SerializeField] private SplineContainer _path;
        [Tooltip("Water level at the start of the centre line, in metres.")]
        [SerializeField] private float _startLevel = 10f;
        [Tooltip("Water level at the end of the centre line, in metres.")]
        [SerializeField] private float _endLevel;

        [Header("Profile")]
        [SerializeField] private RiverProfileSettings _settings = new();

        [Header("Outputs")]
        [Tooltip("River body that gets the water spline and the widths.")]
        [SerializeField] private LoogaWaterBody _body;
        [Tooltip("Spline path that raises the banks to the bank height. Mode Max.")]
        [SerializeField] private LoogaSplinePath _floor;
        [Tooltip("Spline path that cuts the channel to the water depth. Mode Min.")]
        [SerializeField] private LoogaSplinePath _bed;
        [Tooltip("Optional spline path later in the stamp order that cuts the channel again, after roads and other " +
                 "fills. It gets the bed spline and settings. Mode Min.")]
        [SerializeField] private LoogaSplinePath _guard;
        [Tooltip("Ground width beside the water at the bank height, in metres (lowest, highest).")]
        [SerializeField] private Vector2 _floorMargin = new(2f, 6f);
        [Tooltip("Distance over which the banks blend into the valley, in metres.")]
        [SerializeField, Min(0.5f)] private float _floorSmoothness = 10f;
        [Tooltip("Distance over which the bed rises to the banks, in metres. Larger values give gentler banks.")]
        [SerializeField, Min(0.5f)] private float _bedSmoothness = 3f;

        [Header("Valley")]
        [Tooltip("Valley width that gets the average share of the drop, in metres. Narrower reaches get more.")]
        [SerializeField, Min(1f)] private float _valleyReference = 80f;
        [Tooltip("Height over the even water line where the valley side starts, in metres.")]
        [SerializeField, Min(0.5f)] private float _valleyRise = 6f;
        [SerializeField, HideInInspector] private float[] _valleyWidths = new float[0];
        [SerializeField, HideInInspector] private float _valleyLength;

        // Distance between profile stations, in metres.
        private const float StationSpacing = 1f;
        // Distance between generated spline knots, in metres.
        private const float KnotSpacing = 2f;
        // Distance between valley width readings, in metres.
        private const float ValleySpacing = 5f;
        // The valley search stops at this distance from the centre line, in metres.
        private const float ValleySearch = 200f;
        // Step of the valley search, in metres.
        private const float ValleyStep = 2f;
        // Share of the drop of one station: (reference / valley width) ^ power, within these limits.
        private const float ValleyPower = 0.8f;
        private const float MinimumValleyWeight = 0.35f;
        private const float MaximumValleyWeight = 3f;
        // Length of the random floor margin changes, in metres.
        private const float MarginNoiseLength = 70f;

        private readonly List<WaterSplinePoint> _samples = new();
        private RiverProfile _profile;

        public SplineContainer Path => _path;
        public float StartLevel => _startLevel;
        public float EndLevel => _endLevel;
        public RiverProfileSettings Settings => _settings;
        public LoogaWaterBody Body => _body;
        public LoogaSplinePath Floor => _floor;
        public LoogaSplinePath Bed => _bed;
        public LoogaSplinePath Guard => _guard;
        /// <summary>The profile of the last rebuild, or null.</summary>
        public RiverProfile Profile => _profile;
        /// <summary>True when valley widths exist for the current centre line length.</summary>
        public bool HasValley => _valleyWidths.Length > 1 && Mathf.Abs(_valleyLength - PathLength()) < 1f;

        /// <summary>Sets the centre line, the end levels and the outputs. Setup tools use it.</summary>
        public void Configure(SplineContainer path, float startLevel, float endLevel, LoogaWaterBody body,
            LoogaSplinePath floor, LoogaSplinePath bed)
        {
            _path = path;
            _startLevel = startLevel;
            _endLevel = endLevel;
            _body = body;
            _floor = floor;
            _bed = bed;
        }

        /// <summary>Sets the optional guard path that repeats the bed cut later in the stamp order.</summary>
        public void SetGuard(LoogaSplinePath guard)
        {
            _guard = guard;
        }

        /// <summary>
        /// Reads the valley width along the centre line from the active terrains. The width is the distance between
        /// the two sides where the ground rises more than the valley rise over an even water line.
        /// </summary>
        public void ReadValley()
        {
            if (!SamplePath(out float[] stations, out Vector2[] plan)) return;

            float length = stations[stations.Length - 1];
            int count = Mathf.Max(2, Mathf.CeilToInt(length / ValleySpacing) + 1);
            _valleyWidths = new float[count];
            for (int index = 0; index < count; index++)
            {
                float station = Mathf.Min(index * ValleySpacing, length);
                int sample = Mathf.Clamp(Mathf.RoundToInt(station / StationSpacing), 0, stations.Length - 1);
                Vector2 point = plan[sample];
                Vector2 before = plan[Mathf.Max(sample - 2, 0)];
                Vector2 after = plan[Mathf.Min(sample + 2, plan.Length - 1)];
                Vector2 direction = (after - before).normalized;
                Vector2 side = new(-direction.y, direction.x);
                float level = Mathf.Lerp(_startLevel, _endLevel, station / Mathf.Max(length, 1e-3f)) + _valleyRise;
                _valleyWidths[index] = SideDistance(point, side, level) + SideDistance(point, -side, level);
            }
            _valleyLength = length;
        }

        /// <summary>Builds the profile and writes the water spline and the two stamp splines.</summary>
        public void Rebuild()
        {
            if (!SamplePath(out float[] stations, out Vector2[] plan)) return;

            _profile = RiverProfile.Build(stations, _startLevel, _endLevel, ValleyWeights(stations), _settings);
            if (_profile.Stations.Length < 2) return;

            var knots = new List<int>();
            int step = Mathf.Max(1, Mathf.RoundToInt(KnotSpacing / StationSpacing));
            for (int index = 0; index < stations.Length - 1; index += step)
            {
                knots.Add(index);
            }
            knots.Add(stations.Length - 1);

            if (_body)
            {
                SplineContainer container = _body.GetComponent<SplineContainer>();
                if (container && container != _path)
                {
                    WriteSpline(container, knots, plan, 0f, 0f);
                    _body.SetRiver(container, Widths(knots, 0f, 0f), _body.Width, 0f, _body.EndFade,
                        _body.VertexSpacing);
                }
            }
            if (_floor)
            {
                SplineContainer container = _floor.GetComponent<SplineContainer>();
                if (container && container != _path)
                {
                    WriteSpline(container, knots, plan, 1f, 0f);
                    float search = _floorMargin.y + _floorSmoothness + 2f;
                    _floor.SetSpline(container, Widths(knots, 1f, 0f), FalloffEasing.Linear);
                    _floor.SetHeight(HeightCombineMode.Max, 0f, _floorSmoothness, 0f, null, FalloffEasing.Smoothstep);
                    _floor.SetDistanceField(_floor.Resolution, 2, search, _floorSmoothness);
                }
            }
            if (_bed)
            {
                SplineContainer container = _bed.GetComponent<SplineContainer>();
                if (container && container != _path)
                {
                    WriteSpline(container, knots, plan, 0f, 1f);
                    List<LoogaSplinePath.SplineWidths> widths = Widths(knots, 0f, 1f);
                    CutChannel(_bed, container, widths);
                    if (_guard && _guard != _bed) CutChannel(_guard, container, widths);
                }
            }
        }

        private void CutChannel(LoogaSplinePath path, SplineContainer container, List<LoogaSplinePath.SplineWidths> widths)
        {
            path.SetSpline(container, widths, FalloffEasing.Linear);
            path.SetHeight(HeightCombineMode.Min, 0f, _bedSmoothness, 0f, null, FalloffEasing.Linear);
            path.SetDistanceField(path.Resolution, 2, _bedSmoothness + 2f, _bedSmoothness);
        }

        // Knots on the stations: the water level, plus the bank height (floor) or minus the depth (bed). Linear tangents
        // keep the steps sharp: smooth tangents overshoot next to a drop.
        private void WriteSpline(SplineContainer container, List<int> knots, Vector2[] plan, float bank, float bed)
        {
            Matrix4x4 worldToLocal = container.transform.worldToLocalMatrix;
            var spline = new Spline();
            foreach (int index in knots)
            {
                float height = _profile.Level[index] + bank * _profile.Bank[index] - bed * _profile.Depth[index];
                Vector3 local = worldToLocal.MultiplyPoint3x4(new Vector3(plan[index].x, height, plan[index].y));
                spline.Add(new BezierKnot(local), TangentMode.Linear);
            }
            container.Splines = new[] { spline };
        }

        // Half widths in knot units. Water: the water half width. Floor: the water plus the margin. Bed: the flat bed,
        // so that the bed edge, rising over the bed smoothness, meets the water level at the water edge.
        private List<LoogaSplinePath.SplineWidths> Widths(List<int> knots, float floor, float bed)
        {
            var points = new List<Vector2>(knots.Count);
            float offset = _settings.Seed * 7.13f;
            for (int knot = 0; knot < knots.Count; knot++)
            {
                int index = knots[knot];
                float width = _profile.HalfWidth[index];
                if (floor > 0f)
                {
                    float noise = Mathf.PerlinNoise(_profile.Stations[index] / MarginNoiseLength + offset, 0.25f);
                    width += Mathf.Lerp(_floorMargin.x, _floorMargin.y, noise);
                }
                if (bed > 0f)
                {
                    float depth = _profile.Depth[index];
                    float rise = depth / Mathf.Max(depth + _profile.Bank[index], 1e-3f);
                    width = Mathf.Max(0.3f, width - _bedSmoothness * rise);
                }
                points.Add(new Vector2(knot, width));
            }
            var widths = new LoogaSplinePath.SplineWidths();
            widths.Set(points);
            return new List<LoogaSplinePath.SplineWidths> { widths };
        }

        private float[] ValleyWeights(float[] stations)
        {
            if (!HasValley) return null;

            var weights = new float[stations.Length];
            int last = _valleyWidths.Length - 1;
            for (int index = 0; index < stations.Length; index++)
            {
                float position = Mathf.Clamp(stations[index] / ValleySpacing, 0f, last);
                int low = Mathf.Min(Mathf.FloorToInt(position), last - 1);
                float width = Mathf.Lerp(_valleyWidths[low], _valleyWidths[low + 1], position - low);
                float weight = Mathf.Pow(_valleyReference / Mathf.Max(width, 1f), ValleyPower);
                weights[index] = Mathf.Clamp(weight, MinimumValleyWeight, MaximumValleyWeight);
            }
            return weights;
        }

        // Distance from the centre line to the valley side in one direction, or the search distance.
        private static float SideDistance(Vector2 point, Vector2 side, float level)
        {
            for (float distance = ValleyStep; distance <= ValleySearch; distance += ValleyStep)
            {
                Vector2 probe = point + side * distance;
                if (GroundHeight(probe, out float ground) && ground > level) return distance;
            }
            return ValleySearch;
        }

        private static bool GroundHeight(Vector2 point, out float height)
        {
            foreach (UnityEngine.Terrain terrain in UnityEngine.Terrain.activeTerrains)
            {
                Vector3 origin = terrain.transform.position;
                Vector3 size = terrain.terrainData.size;
                if (point.x < origin.x || point.x > origin.x + size.x || point.y < origin.z || point.y > origin.z + size.z)
                {
                    continue;
                }
                height = terrain.SampleHeight(new Vector3(point.x, 0f, point.y)) + origin.y;
                return true;
            }
            height = 0f;
            return false;
        }

        // Stations every metre along the plan of the centre line.
        private bool SamplePath(out float[] stations, out Vector2[] plan)
        {
            stations = null;
            plan = null;
            if (!_path || _path.Splines.Count == 0) return false;

            WaterSplines.Sample(_path.Splines[0], _path.transform.localToWorldMatrix, StationSpacing, _samples);
            if (_samples.Count < 2) return false;

            stations = new float[_samples.Count];
            plan = new Vector2[_samples.Count];
            for (int index = 0; index < _samples.Count; index++)
            {
                Vector3 position = _samples[index].Position;
                plan[index] = new Vector2(position.x, position.z);
                if (index > 0) stations[index] = stations[index - 1] + Vector2.Distance(plan[index - 1], plan[index]);
            }
            return true;
        }

        private float PathLength()
        {
            return SamplePath(out float[] stations, out _) ? stations[stations.Length - 1] : 0f;
        }
    }
}
