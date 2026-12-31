using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Removes placements along the spline path on the same object. Each kind has a full-effect width outside the path
    /// width and a smoothness over which the effect falls to 0. The clear removes object and detail placements of all
    /// stamps that are occluded by paths, independent of the hierarchy order. It uses the distance field of the path,
    /// also when the path component is disabled.
    /// </summary>
    [AddComponentMenu("Looga/Stamps/Path Clear")]
    [RequireComponent(typeof(LoogaSplinePath))]
    public sealed class LoogaPathClear : MonoBehaviour
    {
        /// <summary>Width and smoothness of one clear kind, in metres.</summary>
        [System.Serializable]
        public struct ClearShape
        {
            [Tooltip("Off: this kind is not cleared.")]
            [SerializeField] private bool _enabled;
            [Tooltip("Distance outside the path width with full effect, in metres.")]
            [SerializeField] private float _width;
            [Tooltip("Distance over which the effect falls to 0, in metres.")]
            [SerializeField] private float _smoothness;

            public bool Enabled => _enabled;
            public float Width => _width;
            public float Smoothness => _smoothness;

            public ClearShape(bool enabled, float width, float smoothness)
            {
                _enabled = enabled;
                _width = width;
                _smoothness = smoothness;
            }
        }

        [Tooltip("Clear for object stamps.")]
        [SerializeField] private ClearShape _objects = new ClearShape(true, 1f, 3f);
        [Tooltip("Clear for detail stamps.")]
        [SerializeField] private ClearShape _details = new ClearShape(true, 1f, 3f);

        // 0 = saved with a second object clear, the tree clear. The stamp world joins it with the object clear.
        [SerializeField, HideInInspector] private int _dataVersion;
        [SerializeField, HideInInspector] private ClearShape _trees = new ClearShape(true, 1f, 3f);

        private LoogaSplinePath _path;

        /// <summary>Changes after each settings change. Change tracking compares it.</summary>
        internal int Revision { get; private set; }
        [System.NonSerialized] private int _serializedHash;

        public ClearShape Objects => _objects;
        public ClearShape Details => _details;

        /// <summary>The spline path whose distance field gives the clear.</summary>
        public LoogaSplinePath Path => _path ? _path : _path = GetComponent<LoogaSplinePath>();

        /// <summary>Sets the clear settings. Converters and tests use it.</summary>
        public void SetClear(ClearShape objects, ClearShape details)
        {
            _objects = objects;
            _details = details;
            Revision++;
            LoogaStampWorld.RevisionChanges++;
        }

        // Unity also calls it when the component is added in the editor.
        private void Reset()
        {
            _dataVersion = StampUpgrade.CurrentVersion;
        }

        /// <summary>
        /// Joins the tree clear of old data with the object clear: both removed objects. Returns true when it changed the
        /// component.
        /// </summary>
        internal bool UpgradeData()
        {
            if (_dataVersion >= StampUpgrade.CurrentVersion) return false;
            if (_trees.Enabled)
            {
                _objects = _objects.Enabled
                    ? new ClearShape(true, Mathf.Max(_objects.Width, _trees.Width),
                        Mathf.Max(_objects.Smoothness, _trees.Smoothness))
                    : _trees;
            }
            _dataVersion = StampUpgrade.CurrentVersion;
            Revision++;
            LoogaStampWorld.RevisionChanges++;
            return true;
        }

        /// <summary>World XZ rectangle that decides which tiles get the clear: the cull rectangle of the path.</summary>
        internal Rect GetCullRect()
        {
            return Path ? Path.GetCullRect() : Rect.zero;
        }

        // Unity also calls OnValidate after an undo of another object in the same hierarchy.
        private void OnValidate()
        {
            if (!SerializedState.Changed(this, ref _serializedHash)) return;
            Revision++;
            LoogaStampWorld.RevisionChanges++;
        }
    }
}
