using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Distance source for <see cref="FalloffShape.SplineArea"/>. Closed splines give a signed distance (negative
    /// inside). Open splines give the distance to the line. Several splines in one container combine to their minimum.
    /// A band area has two closed splines: the first is the outer edge, the second is the inner edge. Its field goes
    /// from 0 at the outer edge to -1 at the inner edge, so the fade can change width along the edges. Use a falloff
    /// range of 1 and a boost of 0 with a band.
    /// With child outlines, one area holds any number of places: each child object with a spline is one outline, so one
    /// stamp with this area works at all of them. An edit of one outline updates only the ground near it.
    /// With other areas, one area is the sum of several areas, so one stamp works in all of them, for example a plant
    /// that grows in two biomes.
    /// </summary>
    [AddComponentMenu("Looga/Stamps/Spline Area")]
    public sealed class LoogaSplineArea : MonoBehaviour
    {
        // Scratch list (editor main thread).
        private static readonly List<SplineContainer> Outlines = new();

        [Tooltip("Spline of the area. It can be empty with Child Outlines or Other Areas.")]
        [SerializeField] private SplineContainer _spline;
        [Tooltip("Also use the splines of the child objects. Each active child with a spline is one outline. To add a " +
                 "place, add or duplicate a child. A band ignores it.")]
        [SerializeField] private bool _childOutlines;
        [Tooltip("Also use the outlines of these areas, so one stamp works in all of them. Only their splines count: " +
                 "the other settings, and the areas that they use themselves, have no effect. A band ignores it.")]
        [SerializeField] private List<LoogaSplineArea> _otherAreas = new();
        [Tooltip("Distance field samples across one terrain tile.")]
        [SerializeField] private int _resolution = 1024;
        [Tooltip("Distance in metres that falloffs can use. The distance stops growing at twice this value.")]
        [SerializeField, Min(0f)] private float _maxDistance = 128f;
        [Tooltip("Use the distance to the line also for closed splines.")]
        [SerializeField] private bool _closedAsPath;
        [Tooltip("The first spline is the outer edge and the second spline is the inner edge. The falloff fades between " +
                 "them. Use a range of 1 and a boost of 0. The max distance must reach half the widest gap.")]
        [SerializeField] private bool _band;
        // 0 = saved when the distance stopped at 316 m for all settings. The stamp world converts it.
        [SerializeField, HideInInspector] private int _dataVersion;

        // Distance where the field of an older version stopped, in metres.
        private const float OldReach = 316.2278f;

        public SplineContainer Spline => _spline;
        public int Resolution => _resolution;
        public float MaxDistance => _maxDistance;
        public bool ClosedAsPath => _closedAsPath;
        public bool Band => _band;
        /// <summary>True when the splines of the child objects are part of the area.</summary>
        public bool ChildOutlines => _childOutlines && !_band;
        /// <summary>The areas whose outlines are also part of this area.</summary>
        public IReadOnlyList<LoogaSplineArea> OtherAreas => _otherAreas;
        /// <summary>True when the area can have more outlines than its own spline.</summary>
        public bool CombinesOutlines => !_band && (_childOutlines || _otherAreas.Count > 0);
        /// <summary>Distance in metres where the field stops growing.</summary>
        internal float Reach => _maxDistance * 2f;

        /// <summary>Changes after each settings change. Change tracking compares it.</summary>
        internal int Revision { get; private set; }
        [System.NonSerialized] private int _serializedHash;

        public void Set(SplineContainer spline, int resolution, float maxDistance, bool closedAsPath, bool band = false)
        {
            _spline = spline;
            _resolution = Mathf.Clamp(resolution, 16, 4096);
            _maxDistance = maxDistance;
            _closedAsPath = closedAsPath;
            _band = band;
            Revision++;
            LoogaStampWorld.RevisionChanges++;
        }

        /// <summary>Uses the splines of the child objects as outlines of the area.</summary>
        public void SetChildOutlines(bool childOutlines)
        {
            _childOutlines = childOutlines;
            Revision++;
            LoogaStampWorld.RevisionChanges++;
        }

        /// <summary>Uses the outlines of other areas too.</summary>
        public void SetOtherAreas(IEnumerable<LoogaSplineArea> areas)
        {
            _otherAreas = new List<LoogaSplineArea>(areas);
            Revision++;
            LoogaStampWorld.RevisionChanges++;
        }

        /// <summary>
        /// Gets the spline containers of the area: its own spline, with child outlines the spline of each active child
        /// object, and the same of each active other area.
        /// </summary>
        public void GetOutlines(List<SplineContainer> outlines)
        {
            outlines.Clear();
            AddOutlines(outlines);
            if (_band) return;
            foreach (LoogaSplineArea area in _otherAreas)
            {
                if (area && area != this && area.isActiveAndEnabled) area.AddOutlines(outlines);
            }
        }

        // Two areas can use the same spline, and it counts one time.
        private void AddOutlines(List<SplineContainer> outlines)
        {
            if (_spline && !outlines.Contains(_spline)) outlines.Add(_spline);
            if (!ChildOutlines) return;
            Transform parent = transform;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (!child.gameObject.activeSelf || !child.TryGetComponent(out SplineContainer outline)) continue;
                if (outline.enabled && !outlines.Contains(outline)) outlines.Add(outline);
            }
        }

        // Unity also calls it when the component is added in the editor.
        private void Reset()
        {
            _dataVersion = StampUpgrade.CurrentVersion;
        }

        /// <summary>
        /// Limits the distance of old data to the distance that its field really had. Returns true when it changed the
        /// component.
        /// </summary>
        internal bool UpgradeData()
        {
            if (_dataVersion >= StampUpgrade.CurrentVersion) return false;
            _dataVersion = StampUpgrade.CurrentVersion;
            if (Reach <= OldReach) return true;
            _maxDistance = OldReach * 0.5f;
            Revision++;
            LoogaStampWorld.RevisionChanges++;
            return true;
        }

        // Unity also calls OnValidate after an undo of another object in the same hierarchy.
        private void OnValidate()
        {
            if (!SerializedState.Changed(this, ref _serializedHash)) return;
            Revision++;
            LoogaStampWorld.RevisionChanges++;
        }

        /// <summary>World XZ rectangle of the area plus the reach of its distance.</summary>
        internal Rect GetCullRect()
        {
            if (!CombinesOutlines) return SplineGeometry.CullRect(_spline, Reach);

            Rect? all = null;
            GetOutlines(Outlines);
            foreach (SplineContainer outline in Outlines)
            {
                all = SplineGeometry.Union(all, SplineGeometry.CullRect(outline, Reach));
            }
            return all ?? SplineGeometry.CullRect(null, 0f);
        }

        /// <summary>
        /// True when an outline and the reach of its distance touch a world XZ rectangle. Areas with only their
        /// own spline always give true: their culling rectangle decides.
        /// </summary>
        internal bool ReachesRegion(Rect region)
        {
            if (!CombinesOutlines) return true;
            GetOutlines(Outlines);
            foreach (SplineContainer outline in Outlines)
            {
                if (StampMapping.Touches(SplineGeometry.CullRect(outline, Reach), region)) return true;
            }
            return false;
        }
    }
}
