#ifndef LOOGA_WATER_COMMON_INCLUDED
#define LOOGA_WATER_COMMON_INCLUDED

// Small helpers that the other water modules use: scene depth reads, the weld field between a body
// and a fall sheet, the water depth from the shore map, the water clock, and 2D rotations.

float WaterLoadSceneDepth(int2 pixel)
{
    float depth;
    [branch] if (_LoogaOpaqueDepthOn > 0.5)
    {
        depth = LOAD_TEXTURE2D_X(_LoogaOpaqueDepth, clamp(pixel, 0, int2(_ScreenSize.xy) - 1)).r;
    }
    else
    {
        depth = LoadSceneDepth(pixel);
    }
    return depth;
}

float WaterSceneDepth(float2 uv)
{
    float depth;
    [branch] if (_LoogaOpaqueDepthOn > 0.5)
    {
        depth = WaterLoadSceneDepth(int2(uv * _ScreenSize.xy));
    }
    else
    {
        depth = SampleSceneDepth(uv);
    }
    return depth;
}

// Weld line of a fall sheet at a world XZ point: x = signed distance in meters (positive past the line, where the
// sheet draws), y = 1 within the span of the line. A body without a weld gets a far distance and no span.
float2 WaterWeld(float2 grid)
{
    float2 uv = (grid - _WaterWeldRect.xy) * _WaterWeldRect.zw;
    if (_WaterWeldRect.z <= 0 || any(uv <= 0) || any(uv >= 1)) return float2(-1e4, 0);
    return SAMPLE_TEXTURE2D_LOD(_WaterWeldMap, sampler_LinearClamp, uv, 0).rg;
}

// Distance upstream of the brink, in meters, for a weld field sample (WaterWeld). The weld line lies the sheet
// start upstream of the brink.
float WeldLipDistance(float2 weld)
{
    float end = max(saturate(weld.y / WeldEndSpan), 0.01);
    return _WaterWeldParams.x - weld.x + (1 / end - 1) * WeldEndReach;
}

// The waves move the surface less toward the weld line and not at all on it, so the body and the sheet meet with
// the same vertex positions. 1 without a weld.
float WeldDisplacementCalm(float lipDistance)
{
    if (_WaterWeldRect.z <= 0) return 1;
    return smoothstep(_WaterWeldParams.x, _WaterWeldParams.x + max(_WaterWeldParams.y, 0.01), lipDistance);
}

// Toward the brink the ripples in the light change to a multiple of their strength (Lip Ripples, params z): below 1
// the water smooths out as it speeds up over a smooth crest, above 1 it gets choppy. 1 without a weld.
float WeldNormalCalm(float lipDistance)
{
    if (_WaterWeldRect.z <= 0) return 1;
    float reach = max(_WaterWeldParams.x + _WaterWeldParams.y, 0.01);
    return lerp(_WaterWeldParams.z, 1, smoothstep(0, reach, lipDistance));
}

// Rushing water before the brink, 0 to 1 (Lip Rush, params w): the fast water breaks up into boils and white
// streaks, and its bubbles make it cloudy, so the bed under the lip does not show. 0 without a weld.
float WeldRush(float lipDistance)
{
    if (_WaterWeldRect.z <= 0) return 0;
    float reach = max(_WaterWeldParams.x + _WaterWeldParams.y, 0.01);
    return _WaterWeldParams.w * (1 - smoothstep(0, reach, lipDistance));
}

// Shore data at a point (R signed distance to the water edge, G depth), from a cubic sample of the shore map.
// Near the camera the fine shore map (half metre texels) follows the ground, and it blends to the shore map
// over the outer 15 % of its window.
float2 OceanShore(float2 grid, float2 shoreUV)
{
    float2 shore = LoogaSampleCubic(TEXTURE2D_ARGS(_ShoreMap, sampler_ShoreMap), shoreUV).rg;
    [branch] if (_ShoreFineRect.z > 0)
    {
        float2 fineUV = (grid - _ShoreFineRect.xy) * _ShoreFineRect.zw;
        float2 border = min(fineUV, 1 - fineUV);
        float weight = saturate(min(border.x, border.y) / 0.15);
        [branch] if (weight > 0)
        {
            shore = lerp(shore, SAMPLE_TEXTURE2D_LOD(_ShoreFineMap, sampler_ShoreFineMap, fineUV, 0).rg,
                weight);
        }
    }
    // Toward a weld line the water is open water, not a shore: the outline of the body need not follow the lip,
    // and the coarse shore map has no water past the outline. The waves calm toward the weld line instead.
    float2 weld = WaterWeld(grid);
    float span = saturate((weld.y - WeldEndSpan) / (1 - WeldEndSpan));
    float open = span * (1 - smoothstep(0.5 * WeldGridReach, WeldGridReach, -weld.x));
    return lerp(shore, float2(WeldOpenShoreDistance, WeldOpenDepth), open);
}

// Water depth at a point from the shore map, in meters. The shore map covers the detail area of the body.
// Outside it the water counts as deep. Outside the mesh (shore map depth -1) the depth is 0.
float OceanWaterDepth(float2 grid)
{
    float2 shoreUV = (grid - _ShoreMapRect.xy) * _ShoreMapRect.zw;
    if (_ShoreMapRect.z <= 0 || any(shoreUV <= 0) || any(shoreUV >= 1)) return 10000;
    float depth = OceanShore(grid, shoreUV).g;
    return depth < -0.5 ? 0 : depth;
}

// frac(time x rate) without the precision loss of a large time: whole periods x frac(1024 x rate) stays small.
float WaterClockPhase(float rate)
{
    float phase;
    [branch] if (_LoogaWaterClock.z > 0.5)
    {
        phase = frac(_LoogaWaterClock.x * frac(1024.0 * rate) + _LoogaWaterClock.y * rate);
    }
    else
    {
        phase = frac(_Time.y * rate);
    }
    return phase;
}

float2 Rotate(float2 value, float angle)
{
    float s, c;
    sincos(angle, s, c);
    return float2(c * value.x - s * value.y, s * value.x + c * value.y);
}

// Ocean wave normal, crest height (-1 to 1) and summed cascade foam at a pixel. The slopes of the cascades
// add, each with its normal scale. The mip levels filter the waves that a pixel cannot show. The weight
// scales the wave height. The height and the foam of each cascade fade in shallow water with its depth
// weight, like the vertices. The slopes fade only at the water edge, so shallow water keeps its ripples.
// The gradients come from the grid once, so the samples in the cascade branch need no derivatives of their
// own.
// Cubic B-spline weights for the texel fraction a (GodotOceanWaves, after GPU Gems 2, chapter 20).
float4 CubicWeights(float a)
{
    float a2 = a * a;
    float a3 = a2 * a;
    return float4(-a3 + 3 * a2 - 3 * a + 1, 3 * a3 - 6 * a2 + 4, -3 * a3 + 3 * a2 + 3 * a + 1, a3) / 6;
}

// Turns a normal from the frame of a flat surface (up = +Y) into the frame of a surface with the normal up. A flat
// surface keeps the normal. The fall sheet uses it for the body look on its bend.
half3 RotateFromUp(half3 value, half3 up)
{
    float3 axis = float3(up.z, 0, -up.x);
    return normalize(value * up.y + cross(axis, value) + axis * (dot(axis, value) / max(1 + up.y, 1e-3)));
}

#endif
