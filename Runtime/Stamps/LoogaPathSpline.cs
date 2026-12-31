using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// The splines of one place of a spline path with Child Splines, on a child object of the path. The object has its own
    /// position, splines and extra width. All other settings are on the path. The path applies its places in hierarchy
    /// order, so a lower place does not cut a higher one with the Max mode.
    /// </summary>
    [DisallowMultipleComponent]
    [RequireComponent(typeof(SplineContainer))]
    [AddComponentMenu("Looga/Stamps/Path Spline")]
    public sealed class LoogaPathSpline : MonoBehaviour
    {
        [Tooltip("Extra width along each spline of this object, in metres. Empty = the width of the path.")]
        [SerializeField] private LoogaSplinePath.SplineWidths _widths = new();
        [System.NonSerialized] private int _serializedHash;

        private SplineContainer _spline;

        public SplineContainer Spline => _spline ? _spline : _spline = GetComponent<SplineContainer>();
        public LoogaSplinePath.SplineWidths Widths => _widths;

        /// <summary>Changes after each settings change. Change tracking compares it.</summary>
        internal int Revision { get; private set; }

        /// <summary>Sets the extra width: x = knot position, y = extra width in metres.</summary>
        public void SetWidths(List<Vector2> points)
        {
            _widths.Set(points);
            MarkChanged();
        }

        private void OnValidate()
        {
            if (SerializedState.Changed(this, ref _serializedHash))
            {
                MarkChanged();
            }
        }

        private void MarkChanged()
        {
            Revision++;
            LoogaStampWorld.RevisionChanges++;
        }
    }
}
