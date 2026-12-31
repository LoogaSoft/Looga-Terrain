using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// One place of a stamp with Child Places, on a child object of the stamp. The transform sets the area of the place in
    /// the same way as the transform of a stamp: position, y rotation and scale. All other settings are on the stamp.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Looga/Stamps/Stamp Place")]
    public sealed class LoogaStampPlace : MonoBehaviour
    {
        [Tooltip("Height texture of this place. Empty = the texture of the stamp.")]
        [SerializeField] private LazyLoadReference<Texture2D> _heightTexture;
        [System.NonSerialized] private Texture2D _unsavedHeightTexture;
        [System.NonSerialized] private int _serializedHash;

        /// <summary>The own height texture of the place, or null. The first read loads it in the editor.</summary>
        public Texture2D HeightTexture => StampTexture.Read(_heightTexture, _unsavedHeightTexture);

        /// <summary>True when the place has its own height texture. It does not load the texture.</summary>
        public bool HasHeightTexture => StampTexture.IsSet(_heightTexture, _unsavedHeightTexture);

        /// <summary>The entity ID of the own height texture. It does not load the texture.</summary>
        internal EntityId HeightTextureId => StampTexture.IdOf(_heightTexture, _unsavedHeightTexture);

        /// <summary>Changes after each settings change. Change tracking compares it.</summary>
        internal int Revision { get; private set; }

        /// <summary>World XZ rectangle of the place.</summary>
        internal Rect Area => StampMapping.CullRect(transform);

        /// <summary>Sets the own height texture of the place. Null uses the texture of the stamp.</summary>
        public void SetHeightTexture(Texture2D texture)
        {
            StampTexture.Write(texture, out _heightTexture, out _unsavedHeightTexture);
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
