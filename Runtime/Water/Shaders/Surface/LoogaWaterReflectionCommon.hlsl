#ifndef LOOGA_WATER_REFLECTION_COMMON_INCLUDED
#define LOOGA_WATER_REFLECTION_COMMON_INCLUDED

// The values and functions that the screen trace (LoogaWaterReflectionTrace.compute) and the hardware rays
// (LoogaWaterReflectionRays.compute) of the water reflection share.

#include "Packages/com.unity.render-pipelines.core/ShaderLibrary/Common.hlsl"

// Depth of the water surfaces over the opaque depth, and the opaque depth (both camera resolution).
Texture2D<float> _WaterDepth;
Texture2D<float> _SceneDepth;
// Closest-depth pyramid: mip n holds level n + 1 (level 0 is _SceneDepth).
Texture2D<float> _HiZ;
// Color pyramid of the reflection (level 0 = half the camera resolution).
Texture2D<float4> _Color;
Texture2D<float4> _Source;
RWTexture2D<float4> _Destination;
// Trace: screen UV in the last frame of what each texel reflects (Resolve reads it as _MotionInput).
RWTexture2D<float2> _Motion;
Texture2D<float2> _MotionInput;
Texture2D<float4> _Current;
Texture2D<float4> _History;
SamplerState sampler_LinearClamp;

// GPU matrices of the current frame, with jitter (they match the depth textures).
float4x4 _ViewProjection;
float4x4 _InverseViewProjection;
float4x4 _View;
// View projection of the current and the last frame, without jitter (for the reprojection).
float4x4 _StableViewProjection;
float4x4 _PreviousViewProjection;
// x: 1 = the history is valid. y: share of the history in the result.
float4 _Temporal;
float4 _CameraPosition;
// x: P[2][3], y: P[2][2] of the GPU projection (eye depth = x / (device depth + y)). z: near plane in meters.
// w: size of one pixel at 1 m eye depth, in meters.
float4 _ProjectionTerms;
// xy: camera depth size in pixels. z: trace level count.
float4 _HiZSize;
// x: maximum trace steps. y: hit thickness in meters. z: screen edge fade. w: maximum ray length in meters.
float4 _Trace;
// x: color pyramid level count.
float4 _ColorLevels;
// xy: destination size. zw: source size (camera size for Trace, the level before for Downsample). In texels.
int4 _Size;
int _SourceMip;

#if UNITY_REVERSED_Z
    static const float DepthSign = -1;
#else
    static const float DepthSign = 1;
#endif

// GGX alpha of the reflection cone. The water materials use a smoothness of about 0.9 (roughness 0.1).
static const float ConeAlpha = 0.01;

float EyeDepth(float deviceDepth)
{
    return _ProjectionTerms.x / (deviceDepth + _ProjectionTerms.y);
}

// Color at a hit. The reflection cone widens along the ray, so the hit reads the pyramid level whose texels match half
// the cone width there (a level 0 texel covers 2 x 2 pixels).
float3 HitColor(float2 uv, float rayLength, float hitEyeDepth)
{
    float coneWidth = 2 * ConeAlpha * rayLength;
    float pixelWidth = hitEyeDepth * _ProjectionTerms.w;
    float lod = min(log2(max(0.25 * coneWidth / pixelWidth, 1)), _ColorLevels.x - 1);
    return _Color.SampleLevel(sampler_LinearClamp, uv, lod).rgb;
}

// The water in a texel. False when the 2 x 2 camera pixels show no water. The first pixel with water counts. Water is closer than the
// opaque depth there. direction is the ray of a flat mirror: the ripples move the lookup in the water shader.
bool LoadWater(int2 texel, out float3 positionWS, out float3 direction)
{
    int2 pixel = -1;
    float waterDepth = 0;
    [unroll] for (int i = 0; i < 4; i++)
    {
        int2 candidate = min(texel * 2 + int2(i & 1, i >> 1), _Size.zw - 1);
        float depth = _WaterDepth.Load(int3(candidate, 0));
        bool water = EyeDepth(depth) < EyeDepth(_SceneDepth.Load(int3(candidate, 0))) - 0.01;
        if (water && pixel.x < 0)
        {
            pixel = candidate;
            waterDepth = depth;
        }
    }
    positionWS = ComputeWorldSpacePosition((pixel + 0.5) / _Size.zw, waterDepth, _InverseViewProjection);
    float3 view = normalize(_CameraPosition.xyz - positionWS);
    direction = reflect(-view, float3(0, 1, 0));
    direction.y = abs(direction.y);
    return pixel.x >= 0;
}

// The place of a texel in the last frame. The mirror image of a hit moves under the water plane.
float2 PreviousPlace(int2 texel, float3 positionWS)
{
    // The same texel of the last frame is where the stable (unjittered) projection moves the point.
    float2 now = ComputeNormalizedDeviceCoordinatesWithZ(positionWS, _StableViewProjection).xy;
    float2 then = ComputeNormalizedDeviceCoordinatesWithZ(positionWS, _PreviousViewProjection).xy;
    return ((float2)texel + 0.5) / _Size.xy + then - now;
}

float3 MirrorImage(float3 hitWS, float waterHeight)
{
    return float3(hitWS.x, 2 * waterHeight - hitWS.y, hitWS.z);
}

#endif
