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
    /// </summary>
    [AddComponentMenu("Looga/Stamps/Spline Area")]
    public sealed class LoogaSplineArea : MonoBehaviour
    {
        [SerializeField] private SplineContainer _spline;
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
        /// <summary>Distance in metres where the field stops growing.</summary>
        internal float Reach => _maxDistance * 2f;

        /// <summary>Changes after each settings change. Change tracking compares it.</summary>
        internal int Revision { get; private set; }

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

        private void OnValidate()
        {
            Revision++;
            LoogaStampWorld.RevisionChanges++;
        }

        /// <summary>World XZ rectangle of the area plus the reach of its distance.</summary>
        internal Rect GetCullRect()
        {
            return SplineGeometry.CullRect(_spline, Reach);
        }
    }
}
