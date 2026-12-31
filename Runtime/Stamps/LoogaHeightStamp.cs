using System.Collections.Generic;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    public enum HeightCombineMode
    {
        Override = 0,
        Max = 1,
        Min = 2,
        Add = 3
    }

    // Values must agree with Shaders/HeightStampCore.hlsl.
    public enum FalloffApply
    {
        /// <summary>The falloff weight mixes the stamp height with the previous height.</summary>
        Weight = 0,
        /// <summary>
        /// The stamp surface sinks toward the edge and then applies at full weight. The contour of the stamp against
        /// the ground is the visible outline. Override stamps use Weight.
        /// </summary>
        Sink = 1
    }

    /// <summary>
    /// Changes terrain height in a square area. The transform sets the area: position is the centre and the bottom
    /// height, scale x and z set the size, scale y sets the height range, and the y rotation turns the area.
    /// A parent <see cref="LoogaStampWorld"/> applies its stamps in hierarchy order.
    /// With child places, one stamp works at any number of places: each child object with a <see cref="LoogaStampPlace"/>
    /// sets one area in place of the transform of the stamp. An edit of one place updates only the ground near it.
    /// </summary>
    [AddComponentMenu("Looga/Stamps/Height Stamp")]
    public sealed class LoogaHeightStamp : LoogaHeightModifier
    {
        // Scratch list (editor main thread).
        private static readonly List<LoogaStampPlace> Places = new();

        [Header("Places")]
        [Tooltip("Applies the stamp at each active child object with a Stamp Place, not at its own transform. To add a " +
                 "place, duplicate a child. The places apply in hierarchy order. Keep the scale of this object at 1.")]
        [SerializeField] private bool _childPlaces;

        [Header("Height")]
        [Tooltip("Override = stamp height. Max and Min keep the higher or lower height. Add adds the stamp height.")]
        [SerializeField] private HeightCombineMode _mode = HeightCombineMode.Max;
        [Tooltip("Height texture, 0 = bottom and 1 = top of the stamp. Empty gives a flat plane at the stamp position.")]
        [SerializeField] private LazyLoadReference<Texture2D> _texture;
        [System.NonSerialized] private Texture2D _unsavedTexture;
        [Tooltip("Mip level of the texture samples. Fractions blend two levels. Textures without mipmaps ignore it.")]
        [SerializeField, Range(0f, 6f)] private float _mipBias;
        [Tooltip("Exponent on the texture sample. 1 = unchanged.")]
        [SerializeField, Range(0.1f, 8f)] private float _power = 1f;
        [Tooltip("Height added across the stamp, in stamp height units. " +
                 "X slopes along the stamp X axis, Y slopes along the stamp Z axis.")]
        [SerializeField] private Vector2 _tilt;

        [Header("Falloff")]
        [SerializeField] private StampFalloff _falloff = new StampFalloff();
        [Tooltip("Weight = the falloff mixes the stamp into the ground, so cliffs and ridges become soft ramps. " +
                 "Sink = the stamp sinks toward its edge and keeps its own shape. Max, Min and Add only.")]
        [SerializeField] private FalloffApply _falloffApply = FalloffApply.Weight;
        [Tooltip("Sink: drop of the stamp surface at falloff weight 0, in stamp height units. " +
                 "1 = the top sinks to the bottom. Min stamps rise by the same amount.")]
        [SerializeField, Range(0.1f, 4f)] private float _sinkDepth = 1.2f;

        /// <summary>True when the child places set the areas of the stamp.</summary>
        public bool ChildPlaces => _childPlaces;
        public HeightCombineMode Mode => _mode;
        /// <summary>The height texture. The first read loads it in the editor.</summary>
        public Texture2D Texture => StampTexture.Read(_texture, _unsavedTexture);

        /// <summary>True when the stamp has an existing height texture. It does not load the texture.</summary>
        public bool HasTexture => StampTexture.IsSet(_texture, _unsavedTexture);

        /// <summary>The entity ID of the height texture. It does not load the texture.</summary>
        internal EntityId TextureId => StampTexture.IdOf(_texture, _unsavedTexture);
        public float MipBias => _mipBias;
        public float Power => _power;
        public Vector2 Tilt => _tilt;
        public StampFalloff Falloff => _falloff;
        public FalloffApply FalloffApply => _falloffApply;
        public float SinkDepth => _sinkDepth;

        /// <summary>True when the stamp applies the Sink falloff. Override stamps always use the weight.</summary>
        internal bool Sinks => _falloffApply == FalloffApply.Sink && _mode != HeightCombineMode.Override;

        /// <summary>Height texture of the evaluation: from a texture source or from this stamp.</summary>
        internal Texture EvaluatedTexture => TryGetSource(out LoogaStampTextureSource source) && source.HeightSource
            ? source.HeightTexture
            : Texture;

        /// <summary>Falloff texture that the evaluation uses: from a source or the falloff settings.</summary>
        internal Texture EvaluatedFalloffTexture => LoogaStampTextureSource.FalloffTextureOf(this, _falloff);

        /// <summary>Sets the height settings. Converters and tests use it.</summary>
        public void SetHeight(HeightCombineMode mode, Texture2D texture, float mipBias, float power, Vector2 tilt)
        {
            _mode = mode;
            StampTexture.Write(texture, out _texture, out _unsavedTexture);
            _mipBias = mipBias;
            _power = power;
            _tilt = tilt;
            MarkChanged();
        }

        /// <summary>Sets how the falloff applies. Converters and tests use it.</summary>
        /// <param name="sinkDepth">Sink drop at falloff weight 0, in stamp height units.</param>
        public void SetFalloffApply(FalloffApply apply, float sinkDepth = 1.2f)
        {
            _falloffApply = apply;
            _sinkDepth = Mathf.Clamp(sinkDepth, 0.1f, 4f);
            MarkChanged();
        }

        /// <summary>Applies the stamp at its child places. Off = at its own transform.</summary>
        public void SetChildPlaces(bool childPlaces)
        {
            _childPlaces = childPlaces;
            MarkChanged();
        }

        /// <summary>
        /// Gets the active places of the stamp in apply order. Without child places the list is empty.
        /// </summary>
        public void GetPlaces(List<LoogaStampPlace> places)
        {
            places.Clear();
            if (!_childPlaces) return;
            Transform parent = transform;
            for (int i = 0; i < parent.childCount; i++)
            {
                Transform child = parent.GetChild(i);
                if (!child.gameObject.activeSelf || !child.TryGetComponent(out LoogaStampPlace place)) continue;
                if (place.enabled) places.Add(place);
            }
        }

        /// <summary>The height texture of one place: its own texture, or the texture of the stamp.</summary>
        internal Texture EvaluatedTextureOf(LoogaStampPlace place)
        {
            return place.HasHeightTexture ? place.HeightTexture : EvaluatedTexture;
        }

        // The editor updater compares each place and updates only the ground of a changed place.
        internal override bool ReportsChangedArea => _childPlaces;

        internal override bool ReachesRegion(Rect region)
        {
            if (!Falloff.ReachesRegion(region)) return false;
            if (!_childPlaces) return true;
            GetPlaces(Places);
            foreach (LoogaStampPlace place in Places)
            {
                if (StampMapping.Touches(place.Area, region)) return true;
            }
            return false;
        }

        internal override Rect GetCullRect()
        {
            if (_childPlaces)
            {
                Rect? all = null;
                GetPlaces(Places);
                foreach (LoogaStampPlace place in Places)
                {
                    all = SplineGeometry.Union(all, place.Area);
                }
                return all ?? new Rect(transform.position.x, transform.position.z, 0f, 0f);
            }
            // A spline area falloff limits the stamp to the area. A water area
            // does the same.
            if (_falloff.TryGetAreaRect(out Rect area))
            {
                return area;
            }
            if (_falloff.Shape == FalloffShape.Global && _falloff.PaintedArea && _falloff.PaintedArea.LimitToBounds)
            {
                return StampMapping.CullRect(_falloff.PaintedArea.transform);
            }
            return StampMapping.CullRect(transform);
        }

        private bool TryGetSource(out LoogaStampTextureSource source)
        {
            return TryGetComponent(out source) && source.isActiveAndEnabled;
        }

        private void OnDrawGizmosSelected()
        {
            if (!_childPlaces)
            {
                StampMapping.DrawBox(transform);
                return;
            }
            GetPlaces(Places);
            foreach (LoogaStampPlace place in Places)
            {
                StampMapping.DrawBox(place.transform);
            }
        }
    }
}
