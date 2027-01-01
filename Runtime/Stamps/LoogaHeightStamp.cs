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
        [Tooltip("Smallest detail of the height texture in metres. It sets the mip level from the size of the stamp or place, " +
                 "so all places get the same smoothness. 0 = use the mip bias.")]
        [SerializeField, Min(0f)] private float _detailSize;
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

        [Header("Area Profile")]
        [Tooltip("Shapes the ground along the edge of the spline area or water area of the falloff, for example a shore, " +
                 "a bank or a ramp. Other falloff shapes ignore it.")]
        [SerializeField] private bool _useAreaProfile;
        [Tooltip("Height in metres, added to the stamp height, over the distance from the area edge in metres. " +
                 "Distances inside the area are negative. Past the first and the last key the height stays level. " +
                 "The falloff still sets where the stamp applies.")]
        [SerializeField] private AnimationCurve _areaProfile = AnimationCurve.Linear(0f, 0f, 100f, -10f);

        private const int AreaProfileSamples = 1024;

        // Unity keeps private fields over a script reload, so the texture is not lost.
        private Texture2D _areaProfileTexture;
        private bool _areaProfileChanged;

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
        public float DetailSize => _detailSize;
        public float Power => _power;
        public Vector2 Tilt => _tilt;
        public StampFalloff Falloff => _falloff;
        public FalloffApply FalloffApply => _falloffApply;
        public float SinkDepth => _sinkDepth;

        public bool UseAreaProfile => _useAreaProfile;
        public AnimationCurve AreaProfile => new AnimationCurve(_areaProfile.keys);

        /// <summary>
        /// True when the area profile changes the height: it is on, has keys and the falloff or its places have an area.
        /// </summary>
        internal bool HasAreaProfile => _useAreaProfile && _areaProfile.length > 0 &&
            (_falloff.Shape == FalloffShape.SplineArea && (_falloff.SplineArea || _childPlaces) ||
             _falloff.Shape == FalloffShape.WaterArea && _falloff.WaterArea);

        /// <summary>Distances in metres of the first and the last sample of the profile texture.</summary>
        internal Vector2 AreaProfileSpan
        {
            get
            {
                float first = _areaProfile[0].time;
                return new Vector2(first, Mathf.Max(first + 0.01f, _areaProfile[_areaProfile.length - 1].time));
            }
        }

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

        /// <summary>Sets the smallest detail of the height texture in metres. 0 uses the mip bias.</summary>
        public void SetDetailSize(float metres)
        {
            _detailSize = Mathf.Max(0f, metres);
            MarkChanged();
        }

        /// <summary>The mip level of a height texture on an area: from the detail size, or the mip bias.</summary>
        internal float MipLevelOf(Transform area, Texture texture)
        {
            if (_detailSize <= 0f || !texture) return _mipBias;
            Vector3 size = area.lossyScale;
            float texel = Mathf.Max(Mathf.Abs(size.x) / texture.width, Mathf.Abs(size.z) / texture.height);
            return texel > 0f ? Mathf.Max(0f, Mathf.Log(_detailSize / texel, 2f)) : 0f;
        }

        /// <summary>Sets how the falloff applies. Converters and tests use it.</summary>
        /// <param name="sinkDepth">Sink drop at falloff weight 0, in stamp height units.</param>
        public void SetFalloffApply(FalloffApply apply, float sinkDepth = 1.2f)
        {
            _falloffApply = apply;
            _sinkDepth = Mathf.Clamp(sinkDepth, 0.1f, 4f);
            MarkChanged();
        }

        /// <summary>
        /// Sets the height in metres over the distance from the edge of the falloff area. Null turns the profile off.
        /// </summary>
        public void SetAreaProfile(AnimationCurve profile)
        {
            _useAreaProfile = profile != null;
            if (profile != null) _areaProfile = new AnimationCurve(profile.keys);
            _areaProfileChanged = true;
            MarkChanged();
        }

        /// <summary>The area profile as a texture with one row. The samples go from the first to the last key.</summary>
        internal Texture2D GetAreaProfileTexture()
        {
            if (_areaProfileTexture && !_areaProfileChanged) return _areaProfileTexture;
            if (!_areaProfileTexture)
            {
                _areaProfileTexture = new Texture2D(AreaProfileSamples, 1, TextureFormat.RFloat, false, true)
                {
                    name = "Looga Area Profile",
                    wrapMode = TextureWrapMode.Clamp,
                    filterMode = FilterMode.Bilinear,
                    hideFlags = HideFlags.HideAndDontSave
                };
            }
            Vector2 span = AreaProfileSpan;
            var values = new float[AreaProfileSamples];
            for (int i = 0; i < values.Length; i++)
            {
                values[i] = _areaProfile.Evaluate(Mathf.Lerp(span.x, span.y, i / (values.Length - 1f)));
            }
            _areaProfileTexture.SetPixelData(values, 0);
            _areaProfileTexture.Apply(false, false);
            _areaProfileChanged = false;
            return _areaProfileTexture;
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

        /// <summary>The falloff texture of one place: its own texture, or the falloff texture of the stamp.</summary>
        internal Texture EvaluatedFalloffTextureOf(LoogaStampPlace place)
        {
            return place.HasFalloffTexture ? place.FalloffTexture : EvaluatedFalloffTexture;
        }

        /// <summary>The own spline area of a place when the falloff uses it, or null.</summary>
        internal LoogaSplineArea OwnSplineAreaOf(LoogaStampPlace place)
        {
            return _falloff.Shape == FalloffShape.SplineArea && place.SplineArea ? place.SplineArea : null;
        }

        /// <summary>
        /// World XZ rectangle that a place can change. The own spline area of a place limits it, as for a stamp.
        /// </summary>
        internal Rect AreaOf(LoogaStampPlace place)
        {
            Rect box = StampMapping.CullRect(place.transform);
            LoogaSplineArea own = OwnSplineAreaOf(place);
            if (!own || _falloff.SplineAreaSide == 1) return box;

            Rect area = own.GetCullRect();
            Vector2 min = Vector2.Max(box.min, area.min);
            Vector2 max = Vector2.Min(box.max, area.max);
            return new Rect(min, Vector2.Max(max - min, Vector2.zero));
        }

        // The editor updater compares each place and updates only the ground of a changed place.
        internal override bool ReportsChangedArea => _childPlaces;

        internal override bool ReachesRegion(Rect region)
        {
            bool falloffReaches = Falloff.ReachesRegion(region);
            if (!_childPlaces) return falloffReaches;
            GetPlaces(Places);
            foreach (LoogaStampPlace place in Places)
            {
                if ((falloffReaches || OwnSplineAreaOf(place)) && StampMapping.Touches(AreaOf(place), region)) return true;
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
                    all = SplineGeometry.Union(all, AreaOf(place));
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

        protected override void OnValidate()
        {
            base.OnValidate();
            _areaProfileChanged = true;
        }

        private void OnDestroy()
        {
            if (_areaProfileTexture) DestroyImmediate(_areaProfileTexture);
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
