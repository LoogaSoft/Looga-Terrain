#ifndef LOOGA_WATER_REFLECTION_INCLUDED
#define LOOGA_WATER_REFLECTION_INCLUDED

// Screen-space reflection. LoogaWaterReflectionFeature traces it in a pass of its own (LoogaWaterReflectionTrace.compute):
// one flat-mirror ray for each half-resolution texel of water. The water reads it here.

// The screen-space reflection at a screen position: rgb = reflected color x hit weight, a = hit weight. uvDx and uvDy
// are the screen derivatives of the position. Where they are large (small far ripples move the position much from one
// pixel to the next), the read uses a coarser mip level, so the reflection averages instead of sparkling.
half4 SampleScreenReflection(float2 uv, float2 uvDx, float2 uvDy)
{
    float2 size = _LoogaWaterSsrParams.zw;
    float2 dx = uvDx * size;
    float2 dy = uvDy * size;
    float lod = 0.5 * log2(max(max(dot(dx, dx), dot(dy, dy)), 1e-8));
    lod = clamp(lod, 0, _LoogaWaterSsrParams.x - 1);
    // Two bilinear levels: a trilinear sampler would exceed the sampler limit of the water pass.
    float lower = floor(lod);
    half4 fine = SAMPLE_TEXTURE2D_LOD(_LoogaWaterSsr, sampler_LinearClamp, uv, lower);
    half4 coarse = SAMPLE_TEXTURE2D_LOD(_LoogaWaterSsr, sampler_LinearClamp, uv, lower + 1);
    return lerp(fine, coarse, lod - lower);
}

#endif
