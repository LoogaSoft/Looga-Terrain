using System;
using UnityEngine;

namespace LoogaSoft.Terrain
{
    /// <summary>
    /// One feature of a terrain, for example its renderer or its plants. The LoogaTerrainTile component of the terrain
    /// owns the parts. A part runs while it is enabled and its tile is active.
    /// </summary>
    public abstract class LoogaTerrainPart
    {
        private UnityEngine.Terrain _source;
        private bool _enabled;
        private bool _attached;

        protected LoogaTerrainPart(MonoBehaviour owner)
        {
            Owner = owner ? owner : throw new ArgumentNullException(nameof(owner));
        }

        /// <summary>The component that owns this part. Messages and integration blocks use it as their object.</summary>
        public MonoBehaviour Owner { get; }

        /// <summary>The native terrain used for authoring and collision.</summary>
        public UnityEngine.Terrain Source
        {
            get
            {
                if (!_source && Owner)
                {
                    _source = Owner.GetComponent<UnityEngine.Terrain>();
                }
                return _source;
            }
        }

        /// <summary>The requested state. The part runs only while its tile is active too.</summary>
        public bool Enabled
        {
            get => _enabled;
            set
            {
                _enabled = value;
                Refresh();
            }
        }

        /// <summary>True while the part runs.</summary>
        public bool IsActive { get; private set; }

        /// <summary>Starts the part if it is enabled. The owner calls this in OnEnable.</summary>
        public void Attach()
        {
            _attached = true;
            Refresh();
        }

        /// <summary>Stops the part and frees its resources. The owner calls this in OnDisable.</summary>
        public void Detach()
        {
            _attached = false;
            Refresh();
        }

        protected abstract void OnStarted();

        protected abstract void OnStopped();

        private void Refresh()
        {
            bool active = _enabled && _attached;
            if (active == IsActive) return;

            IsActive = active;
            if (active)
            {
                OnStarted();
            }
            else
            {
                OnStopped();
            }
        }

        /// <summary>True when the part exists and its owner is not destroyed.</summary>
        public static implicit operator bool(LoogaTerrainPart part)
        {
            return part is not null && part.Owner;
        }
    }
}
