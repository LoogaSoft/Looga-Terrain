#ifndef LOOGA_HEIGHT_STAMP_CORE_INCLUDED
#define LOOGA_HEIGHT_STAMP_CORE_INCLUDED

// Per-sample math of height stamps and spline paths. Heights are in heightmap texture units: one unit is twice the terrain height.

#include "StampFalloff.hlsl"

#define MAXIMUM_HEIGHT (32766.0 / 65535.0)
#define COMBINE_OVERRIDE 0
#define COMBINE_MAX 1
#define COMBINE_MIN 2
#define COMBINE_ADD 3

// Noise UV = tile position * zw + xy, the world position / LOOGA_NOISE_UNIT.
float4 _NoiseTransform;
float _RealHeight;
float _TerrainHeight;
int _CombineMode;

Texture2D<float4> _StampTexture;
SamplerState sampler_StampTexture;
float _MipBias;
int _UsePowerTilt;
float _Power;
float2 _Tilt;
// Stamp bottom and top height in heightmap texture units.
float2 _HeightRange;
// Values must agree with FalloffApply in LoogaHeightStamp.cs. The C# side sends Weight for Override stamps.
#define LOOGA_FALLOFF_APPLY_WEIGHT 0
#define LOOGA_FALLOFF_APPLY_SINK 1
int _FalloffApply;
// Sink: drop at falloff weight 0 in stamp height units.
float _SinkDepth;
// Area profile: height in metres over the distance to the area edge. The first and the last texel hold the values at the
// distances x and y.
int _UseAreaProfile;
Texture2D<float> _AreaProfile;
float2 _AreaProfileSpan;

// Spline path. The distance texture holds x = distance outside the spline width (metres) and y = world height of the
// nearest polyline vertex.
Texture2D<float4> _PathDistance;
SamplerState sampler_PathDistance;
float _PathWidth;
float _PathSmoothness;
float _PathTrench;
int _PathUseTrenchCurve;
Texture2D<float> _PathTrenchCurve;
SamplerState sampler_PathTrenchCurve;
int _PathEasing;
int _PathNoiseLevelCount;
float4 _PathNoiseLevels[LOOGA_NOISE_LEVELS];
// Extra full-effect width (metres) where the path stands above the old ground, reached at _PathFillRamp metres of fill.
float _PathFillShoulder;
float _PathFillRamp;

// Snapshot limit offset in heightmap texture units.
float _SnapshotOffset;

// Water bed. The field holds x = signed distance past the water edge (negative inside) and y = water level of the
// nearest edge, in metres. Params: x = max depth, y = 3 / shelf width, z = beach width,
// w = beach max height. All in metres.
Texture2D<float4> _WaterBedField;
SamplerState sampler_WaterBedField;
float4 _WaterBedParams;
// Level ground around the water: x = height above the water, y = width, z = blend distance, all in metres, w = 1 when on.
float4 _WaterBedRim;
float _WaterBedStrength;
float _WaterBedNotFound;
int _WaterBedNoiseLevelCount;
float4 _WaterBedNoiseLevels[LOOGA_NOISE_LEVELS];
// Drop-off beyond the shelf: x = extra depth, y = start distance, z = width, all in metres. Noise moves the start.
float4 _WaterBedDrop;
// Ground this far below the bed keeps its height, in metres.
float _WaterBedKeepDepth;
// Optional drop area: signed distance to a spline area in metres (negative inside).
int _WaterBedUseDropArea;
float _WaterBedDropAreaFade;
Texture2D<float4> _WaterBedDropArea;
SamplerState sampler_WaterBedDropArea;
int _WaterBedDropNoiseLevelCount;
float4 _WaterBedDropNoiseLevels[LOOGA_NOISE_LEVELS];

// Pads. The field holds x = smallest distance outside a pad as a part of its fade (0 or less inside) and y = world height
// of the pad ground. The noise is like one level of _NoiseLevels, with its amplitude as a part of the fade.
Texture2D<float4> _PadField;
SamplerState sampler_PadField;
float4 _PadNoiseParams;

float CombineHeight(float oldHeight, float newHeight)
{
    float height = oldHeight + newHeight;
    if (_CombineMode == COMBINE_OVERRIDE) height = newHeight;
    else if (_CombineMode == COMBINE_MAX) height = max(oldHeight, newHeight);
    else if (_CombineMode == COMBINE_MIN) height = min(oldHeight, newHeight);
    return height;
}

float2 NoiseUv(float2 tileUv)
{
    return tileUv * _NoiseTransform.zw + _NoiseTransform.xy;
}

float AreaProfile(float2 tileUv)
{
    float width, height;
    _AreaProfile.GetDimensions(width, height);
    float position = saturate((AreaField(tileUv) - _AreaProfileSpan.x) / (_AreaProfileSpan.y - _AreaProfileSpan.x));
    return _AreaProfile.SampleLevel(looga_linear_clamp_sampler, float2((position * (width - 1) + 0.5) / width, 0.5), 0);
}

// New height of a sample inside the stamp square.
float StampHeight(float oldHeight, FalloffInput input)
{
    bool sink = _FalloffApply == LOOGA_FALLOFF_APPLY_SINK;
    float falloff = sink ? SinkFalloff(input) : StampFalloff(input);
    float stampSample = _StampTexture.SampleLevel(sampler_StampTexture, input.stampUv, _MipBias).r;
    if (_UsePowerTilt)
    {
        // A UNORM sample is never negative; max only tells the compiler so.
        stampSample = pow(max(stampSample, 0.0), _Power);
        float2 tilt = lerp(float2(-1, -1), float2(1, 1), input.stampUv) * _Tilt;
        stampSample += tilt.x + tilt.y;
    }
    float range = _HeightRange.y - _HeightRange.x;
    float newHeight = _HeightRange.x + stampSample * range;
    if (_UseAreaProfile) newHeight += AreaProfile(input.tileUv) / _RealHeight;
    if (sink)
    {
        // The surface sinks toward the edge until the combine keeps the previous height there. A Min stamp rises.
        // An Add stamp sinks by its top height, so the added height reaches 0 also with a raised bottom.
        float drop = _SinkDepth * (1 - falloff);
        if (_CombineMode == COMBINE_MIN) newHeight += drop * range;
        else if (_CombineMode == COMBINE_ADD) newHeight -= drop * max(_HeightRange.y, range);
        else newHeight -= drop * range;
    }
    newHeight = saturate(newHeight);
    float combined = CombineHeight(oldHeight, newHeight);
    return clamp(sink ? combined : lerp(oldHeight, combined, falloff), 0, MAXIMUM_HEIGHT);
}

// New height of a sample for a snapshot limit (Override, Max or Min). The snapshot height is in heightmap texture units.
float SnapshotLimitHeight(float oldHeight, float snapshotHeight, FalloffInput input)
{
    float falloff = StampFalloff(input);
    float limit = saturate(snapshotHeight + _SnapshotOffset);
    return clamp(lerp(oldHeight, CombineHeight(oldHeight, limit), falloff), 0, MAXIMUM_HEIGHT);
}

// New height of a sample for a water bed. Inside the water the bed replaces the height. In the beach band outside
// the water it only lowers low ground. The rim replaces the height around the water. The stamp falloff limits all.
float WaterBedHeight(float oldHeight, FalloffInput input)
{
    float2 tileUv = input.tileUv;
    float2 water = _WaterBedField.SampleLevel(sampler_WaterBedField, GridUv(_WaterBedField, tileUv), 0).xy;
    float distance = water.x;
    float level = water.y;
    float height = oldHeight;
    float reach = max(_WaterBedParams.z, _WaterBedRim.y + _WaterBedRim.z);
    // Outside the beach band and the rim, or no water in reach: the ground keeps its height.
    if (distance < reach && !(level < -0.5 * _WaterBedNotFound))
    {
        float oldWorld = oldHeight * _RealHeight + _TerrainHeight;
        float maxDepth = _WaterBedParams.x;
        float newWorld;
        if (distance <= 0)
        {
            float fraction = 1 - exp(distance * _WaterBedParams.y);
            float depth = maxDepth * fraction;
            float noise = 0;
            LOOGA_ADD_NOISE(noise, NoiseUv(tileUv), _WaterBedNoiseLevelCount, _WaterBedNoiseLevels, 0)
            depth += noise * fraction;
            if (_WaterBedDrop.x > 0)
            {
                // A smooth step from the drop-off start, so the slope has no crease at either end.
                float start = _WaterBedDrop.y;
                LOOGA_ADD_NOISE(start, NoiseUv(tileUv), _WaterBedDropNoiseLevelCount, _WaterBedDropNoiseLevels, 0)
                float inside = distance < -0.5 * _WaterBedNotFound ? _WaterBedNotFound : -distance;
                float drop = smoothstep(0, 1, saturate((inside - start) / max(_WaterBedDrop.z, 1)));
                if (_WaterBedUseDropArea)
                {
                    float areaDistance = _WaterBedDropArea.SampleLevel(sampler_WaterBedDropArea,
                        GridUv(_WaterBedDropArea, tileUv), 0).r;
                    drop *= smoothstep(0, 1, saturate(-areaDistance / max(_WaterBedDropAreaFade, 1)));
                }
                depth += _WaterBedDrop.x * drop;
            }
            // The rim height fades out as the bed goes down, so the ground has no step at the water edge.
            float bed = level - max(depth, 0) + _WaterBedRim.x * (1 - fraction);
            // Ground well above the water (a cliff or a rock) or far below the bed (a gorge) keeps its height.
            float keep = smoothstep(0.75 * _WaterBedParams.w, _WaterBedParams.w, oldWorld - level);
            keep = max(keep, smoothstep(0.75 * _WaterBedKeepDepth, _WaterBedKeepDepth, bed - oldWorld));
            newWorld = lerp(bed, oldWorld, keep);
        }
        else
        {
            // The beach continues the slope of the bed at the edge, up to the band width.
            float beach = level + distance * maxDepth * _WaterBedParams.y;
            float band = _WaterBedParams.z > 0 ? 1 - smoothstep(0, _WaterBedParams.z, distance) : 0;
            // Ground well above the beach slope, such as a cliff, keeps its height.
            float low = 1 - smoothstep(0.75 * _WaterBedParams.w, _WaterBedParams.w, oldWorld - beach);
            newWorld = lerp(oldWorld, min(oldWorld, beach), band * low);
            float rim = 1 - smoothstep(0, 1, saturate((distance - _WaterBedRim.y) / max(_WaterBedRim.z, 0.001)));
            newWorld = lerp(newWorld, level + _WaterBedRim.x, rim * _WaterBedRim.w);
        }
        newWorld = lerp(oldWorld, newWorld, _WaterBedStrength * StampFalloff(input));
        height = clamp((newWorld - _TerrainHeight) / _RealHeight, 0, MAXIMUM_HEIGHT);
    }
    return height;
}

// New height of a sample for a pad stamp: the pad height inside a pad, and a slope to the old height over the fade.
float PadHeight(float oldHeight, float2 tileUv)
{
    float2 pad = _PadField.SampleLevel(sampler_PadField, GridUv(_PadField, tileUv), 0).xy;
    float height = oldHeight;
    if (pad.x < 1)
    {
        float weight = EaseFalloff(saturate(1 - pad.x));
        if (_PadNoiseParams.y > 0)
        {
            // The noise makes the slope shorter or longer. It does not move the pad edge.
            float noise = NoiseValue(NoiseUv(tileUv), _PadNoiseParams) * (1 - weight);
            weight = EaseFalloff(saturate((1 - pad.x) / max(0.0001, 1 - noise)));
        }
        height = clamp(lerp(oldHeight, saturate((pad.y - _TerrainHeight) / _RealHeight), weight), 0, MAXIMUM_HEIGHT);
    }
    return height;
}

float EasePath(float weight)
{
    float eased = weight;
    if (_PathEasing == LOOGA_EASING_SMOOTHSTEP) eased = smoothstep(0, 1, weight);
    else if (_PathEasing == LOOGA_EASING_EASE_IN) eased = weight * weight;
    else if (_PathEasing == LOOGA_EASING_EASE_OUT) eased = 1 - (1 - weight) * (1 - weight);
    else if (_PathEasing == LOOGA_EASING_EASE_IN_OUT)
    {
        eased = weight < 0.5 ? 2 * weight * weight : 1 - pow(-2 * weight + 2, 2) / 2;
    }
    return eased;
}

// New height of a sample for a spline path.
float PathHeight(float oldHeight, float2 tileUv)
{
    float2 data = _PathDistance.SampleLevel(sampler_PathDistance, GridUv(_PathDistance, tileUv), 0).xy;
    float distance = data.x;
    float pathHeight = data.y;

    // A fill shoulder widens the level part where the path is above the old ground, so the embankment starts
    // further out. The share grows with the fill, so cut and level ground keep the plain width.
    float fill = (pathHeight - _TerrainHeight) - oldHeight * _RealHeight;
    float width = _PathWidth + _PathFillShoulder * saturate(fill / max(0.001, _PathFillRamp));
    float edge = width + _PathSmoothness;
    float weight = 1 - saturate((distance - width) / max(0.001, edge - width));
    weight = EasePath(weight);
    if (_PathNoiseLevelCount > 0)
    {
        // The noise lowers the embankment most at weight 0.5 and not at all at weight 0 or 1.
        float strength = 1.0 - abs(weight - 0.5) * 2;
        strength = 1 - (1 - strength) * (1 - strength);
        float noise = 0;
        LOOGA_ADD_NOISE(noise, NoiseUv(tileUv), _PathNoiseLevelCount, _PathNoiseLevels, 0)
        pathHeight -= abs(noise * strength);
    }
    pathHeight -= _TerrainHeight;

    float trench = _PathTrench;
    if (_PathUseTrenchCurve)
    {
        trench = _PathTrenchCurve.SampleLevel(sampler_PathTrenchCurve, float2(distance / edge, 0.5), 0);
    }
    pathHeight = lerp(pathHeight, pathHeight - trench, 1.0 - saturate(smoothstep(width, edge, distance)));

    float newHeight = saturate(lerp(oldHeight, pathHeight / _RealHeight, weight));
    return clamp(lerp(oldHeight, CombineHeight(oldHeight, newHeight), weight), 0, MAXIMUM_HEIGHT);
}

#endif
