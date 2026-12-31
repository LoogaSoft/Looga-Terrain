using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Makes level ground inside each outline of a spline area, for example for building sites and parking areas. Each
    /// outline is one pad: its ground gets the height of the outline object. Outside the outline the ground goes back to
    /// its old height over the fade distance. Where the edges of two pads meet, their heights blend, and each pad stays
    /// level. The order of the pads does not change the result.
    /// </summary>
    /// <remarks>
    /// A texture stamp and a clear stamp on the same object, with the same spline area, give the ground material and
    /// remove the plants of all pads.
    /// </remarks>
    [AddComponentMenu("Looga/Stamps/Pad Stamp")]
    public sealed class LoogaPadStamp : LoogaHeightModifier
    {
        // Scratch list (editor main thread).
        private static readonly List<SplineContainer> Outlines = new();

        [Tooltip("Outlines of the pads. The ground inside each outline gets the height of the outline object.")]
        [SerializeField] private LoogaSplineArea _area;
        [Tooltip("Distance outside an outline over which the ground goes back to its old height, in metres. A Pad " +
                 "component on the outline object can set its own fade.")]
        [SerializeField, Min(0f)] private float _fade = 10f;
        [Tooltip("Shape of the slope between the pad and the old ground.")]
        [SerializeField] private FalloffEasing _easing = FalloffEasing.Smoothstep;

        [Header("Edge Noise")]
        [Tooltip("Part of the fade that the noise can move. 0 = an even slope.")]
        [SerializeField, Range(0f, 0.9f)] private float _noiseStrength = 0.5f;
        [Tooltip("Size of the noise, in metres.")]
        [SerializeField, Min(1f)] private float _noiseSize = 30f;

        public LoogaSplineArea Area => _area;
        public float Fade => _fade;
        public FalloffEasing Easing => _easing;
        public float NoiseStrength => _noiseStrength;
        public float NoiseSize => _noiseSize;

        /// <summary>Frequency, amplitude, offset and balance of the edge noise for the shaders.</summary>
        internal Vector4 NoiseParameters =>
            new Vector4(StampMapping.NoiseUnit / Mathf.Max(1f, _noiseSize), _noiseStrength, 0f, 0f);

        public void Set(LoogaSplineArea area, float fade, FalloffEasing easing = FalloffEasing.Smoothstep)
        {
            _area = area;
            _fade = Mathf.Max(0f, fade);
            _easing = easing;
            MarkChanged();
        }

        /// <summary>Sets the edge noise. Strength is a part of the fade, size is in metres.</summary>
        public void SetNoise(float strength, float size)
        {
            _noiseStrength = Mathf.Clamp(strength, 0f, 0.9f);
            _noiseSize = Mathf.Max(1f, size);
            MarkChanged();
        }

        /// <summary>True when the stamp makes the ground of one pad level.</summary>
        internal static bool Levels(SplineContainer outline)
        {
            return !outline.TryGetComponent(out LoogaPad pad) || pad.LevelGround;
        }

        /// <summary>Fade of one pad in metres.</summary>
        internal float FadeOf(SplineContainer outline)
        {
            return outline.TryGetComponent(out LoogaPad pad) && pad.Fade > 0f ? pad.Fade : _fade;
        }

        /// <summary>The largest fade of all pads in metres.</summary>
        internal float LargestFade()
        {
            float largest = 0f;
            if (!_area) return largest;
            _area.GetOutlines(Outlines);
            foreach (SplineContainer outline in Outlines)
            {
                largest = Mathf.Max(largest, FadeOf(outline));
            }
            return largest;
        }

        internal override Rect GetCullRect()
        {
            Rect? all = null;
            if (_area)
            {
                _area.GetOutlines(Outlines);
                foreach (SplineContainer outline in Outlines)
                {
                    if (!Levels(outline)) continue;
                    all = SplineGeometry.Union(all, SplineGeometry.CullRect(outline, FadeOf(outline)));
                }
            }
            return all ?? new Rect(transform.position.x, transform.position.z, 0f, 0f);
        }

        internal override bool ReachesRegion(Rect region)
        {
            if (!_area) return false;
            _area.GetOutlines(Outlines);
            foreach (SplineContainer outline in Outlines)
            {
                if (Levels(outline) &&
                    StampMapping.Touches(SplineGeometry.CullRect(outline, FadeOf(outline)), region)) return true;
            }
            return false;
        }
    }
}
