using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// Converts values of stamps that were saved in an older version. The stamp world converts its stamps one time, so old
    /// scenes keep about the same look. The old slope value was not the angle of the ground and depended on the terrain size
    /// and height: on a tile of 1 km with a height of 2 km, 30 was a true angle of 64 degrees.
    /// </summary>
    internal readonly struct StampUpgrade
    {
        /// <summary>Data version of the stamps that this class writes. Stamps saved before it load as version 0.</summary>
        internal const int CurrentVersion = 1;

        private const float AlignmentAngle = 30f;
        private const float DerivativeStep = 0.5f;

        // Terrain width divided by the height of one heightmap unit (twice the terrain height).
        private readonly float _ratio;

        internal StampUpgrade(float tileWidth, float realHeight)
        {
            _ratio = tileWidth / Mathf.Max(realHeight, 1e-3f);
        }

        /// <summary>The value that the old filter measured on ground with this true angle, in degrees.</summary>
        internal float ToReading(float angle)
        {
            float slope = Mathf.Tan(Mathf.Clamp(angle, 0f, 89.99f) * Mathf.Deg2Rad) * _ratio;
            float up = 1f / Mathf.Sqrt(1f + slope * slope);
            return Mathf.PI * 0.5f * Mathf.Acos(Mathf.Clamp(0.5f * up + 0.5f, -1f, 1f)) * Mathf.Rad2Deg;
        }

        /// <summary>
        /// The true angle for an old limit. Limits outside the range of the old values keep their distance to it, so they
        /// still never or always take the ground.
        /// </summary>
        internal float ToAngle(float reading)
        {
            if (reading <= 0f) return reading;
            float highest = ToReading(90f);
            if (reading >= highest) return 90f + reading - highest;
            float low = 0f;
            float high = 90f;
            for (int i = 0; i < 24; i++)
            {
                float middle = (low + high) * 0.5f;
                if (ToReading(middle) < reading)
                {
                    low = middle;
                }
                else
                {
                    high = middle;
                }
            }
            return (low + high) * 0.5f;
        }

        /// <summary>Converts the limits, the smooth edges and the noise strength of a slope filter.</summary>
        internal void Convert(StampRangeFilter filter)
        {
            Vector2 range = filter.Range;
            Vector2 smoothness = filter.Smoothness;
            var angles = new Vector2(ToAngle(range.x), ToAngle(range.y));
            var edges = new Vector2(angles.x - ToAngle(range.x - smoothness.x),
                ToAngle(range.y + smoothness.y) - angles.y);
            filter.Set(filter.Enabled, angles, Vector2.Max(edges, Vector2.zero), filter.Weight);
            StampNoiseSettings noise = filter.Noise;
            if (noise.Type == StampNoiseType.None) return;
            float limit = range.y < ToReading(90f) ? range.y : range.x;
            float growth = (ToAngle(limit + DerivativeStep) - ToAngle(limit - DerivativeStep)) / (2f * DerivativeStep);
            noise.Set(noise.Type, noise.Frequency, noise.Amplitude * growth, noise.Offset, noise.Balance);
        }

        /// <summary>
        /// Converts a slope alignment to the share of the true angle that gives about the same tilt on ground of 30 degrees.
        /// The old alignment turned objects much less than the ground.
        /// </summary>
        internal float ConvertAlignment(float alignment)
        {
            float slope = Mathf.Tan(AlignmentAngle * Mathf.Deg2Rad) * _ratio;
            float oldTilt = slope / Mathf.Sqrt(1f + slope * slope) * 90f;
            return Mathf.Clamp01(alignment * oldTilt / AlignmentAngle);
        }
    }
}
