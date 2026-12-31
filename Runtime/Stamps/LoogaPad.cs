using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Settings of one pad of a <see cref="LoogaPadStamp"/>. It is on the object with the outline spline. A pad needs
    /// it only for settings of its own.
    /// </summary>
    [DisallowMultipleComponent]
    [AddComponentMenu("Looga/Stamps/Pad")]
    public class LoogaPad : MonoBehaviour
    {
        [Tooltip("Makes the ground of the pad level at the height of this object. Off = the ground keeps its shape, and the " +
                 "pad only gets the ground texture and the clear.")]
        [SerializeField] private bool _levelGround = true;
        [Tooltip("Distance outside the outline over which the ground goes back to its old height, in metres. " +
                 "0 = the fade of the pad stamp.")]
        [SerializeField, Min(0f)] private float _fade;
        [System.NonSerialized] private int _serializedHash;

        /// <summary>True when the pad stamp makes the ground of this pad level.</summary>
        public bool LevelGround
        {
            get => _levelGround;
            set
            {
                _levelGround = value;
                LoogaStampWorld.RevisionChanges++;
            }
        }

        /// <summary>Fade of this pad in metres. 0 uses the fade of the pad stamp.</summary>
        public float Fade
        {
            get => _fade;
            set
            {
                _fade = Mathf.Max(0f, value);
                LoogaStampWorld.RevisionChanges++;
            }
        }

        // Unity also calls OnValidate after an undo of another object in the same hierarchy.
        private void OnValidate()
        {
            if (!SerializedState.Changed(this, ref _serializedHash)) return;
            LoogaStampWorld.RevisionChanges++;
        }
    }
}
