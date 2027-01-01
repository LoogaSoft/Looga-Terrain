using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// One place of a stamp with Child Places, on a child object of the stamp. The transform sets the area of the place in
    /// the same way as the transform of a stamp: position, y rotation and scale. A place can have its own textures, spline
    /// area and painted area. All other settings are on the stamp.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Looga/Stamps/Stamp Place")]
    public sealed class LoogaStampPlace : MonoBehaviour
    {
        [Tooltip("Height texture of this place. Empty = the texture of the stamp.")]
        [SerializeField] private LazyLoadReference<Texture2D> _heightTexture;
        [Tooltip("Falloff texture of this place, for a stamp with a Texture falloff. Empty = the falloff texture of the stamp.")]
        [SerializeField] private LazyLoadReference<Texture2D> _falloffTexture;
        [Tooltip("Spline area of this place, for a stamp with a Spline Area falloff. Empty = the spline area of the stamp.")]
        [SerializeField] private LoogaSplineArea _splineArea;
        [Tooltip("Painted area that limits this place. Empty = the painted area of the stamp.")]
        [SerializeField] private LoogaPaintedArea _paintedArea;
        [System.NonSerialized] private Texture2D _unsavedHeightTexture;
        [System.NonSerialized] private Texture2D _unsavedFalloffTexture;
        [System.NonSerialized] private int _serializedHash;

        /// <summary>The own height texture of the place, or null. The first read loads it in the editor.</summary>
        public Texture2D HeightTexture => StampTexture.Read(_heightTexture, _unsavedHeightTexture);

        /// <summary>True when the place has its own height texture. It does not load the texture.</summary>
        public bool HasHeightTexture => StampTexture.IsSet(_heightTexture, _unsavedHeightTexture);

        /// <summary>The entity ID of the own height texture. It does not load the texture.</summary>
        internal EntityId HeightTextureId => StampTexture.IdOf(_heightTexture, _unsavedHeightTexture);

        /// <summary>The own falloff texture of the place, or null. The first read loads it in the editor.</summary>
        public Texture2D FalloffTexture => StampTexture.Read(_falloffTexture, _unsavedFalloffTexture);

        /// <summary>True when the place has its own falloff texture. It does not load the texture.</summary>
        public bool HasFalloffTexture => StampTexture.IsSet(_falloffTexture, _unsavedFalloffTexture);

        /// <summary>The entity ID of the own falloff texture. It does not load the texture.</summary>
        internal EntityId FalloffTextureId => StampTexture.IdOf(_falloffTexture, _unsavedFalloffTexture);

        /// <summary>The own spline area of the place, or null.</summary>
        public LoogaSplineArea SplineArea => _splineArea;

        /// <summary>The own painted area of the place, or null.</summary>
        public LoogaPaintedArea PaintedArea => _paintedArea;

        /// <summary>Changes after each settings change. Change tracking compares it.</summary>
        internal int Revision { get; private set; }

        /// <summary>Sets the own height texture of the place. Null uses the texture of the stamp.</summary>
        public void SetHeightTexture(Texture2D texture)
        {
            StampTexture.Write(texture, out _heightTexture, out _unsavedHeightTexture);
            MarkChanged();
        }

        /// <summary>Sets the own falloff texture of the place. Null uses the falloff texture of the stamp.</summary>
        public void SetFalloffTexture(Texture2D texture)
        {
            StampTexture.Write(texture, out _falloffTexture, out _unsavedFalloffTexture);
            MarkChanged();
        }

        /// <summary>Sets the own spline area of the place. Null uses the spline area of the stamp.</summary>
        public void SetSplineArea(LoogaSplineArea area)
        {
            _splineArea = area;
            MarkChanged();
        }

        /// <summary>Sets the own painted area of the place. Null uses the painted area of the stamp.</summary>
        public void SetPaintedArea(LoogaPaintedArea area)
        {
            _paintedArea = area;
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

        private void OnDrawGizmosSelected()
        {
            StampMapping.DrawBox(transform);
        }
    }
}
