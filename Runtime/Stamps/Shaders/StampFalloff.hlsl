#ifndef LOOGA_STAMP_FALLOFF_INCLUDED
#define LOOGA_STAMP_FALLOFF_INCLUDED

#include "StampNoise.hlsl"
#include "TileGrid.hlsl"

// Falloff weight of a stamp in stamp space. Stamp UV (0.5, 0.5) is the stamp centre.
// Values must agree with StampFalloff.cs (FalloffShape, FalloffEasing, StampNoiseSpace).

#define LOOGA_FALLOFF_GLOBAL 0
#define LOOGA_FALLOFF_BOX 1
#define LOOGA_FALLOFF_RANGE 2
#define LOOGA_FALLOFF_TEXTURE 3
#define LOOGA_FALLOFF_SPLINE_AREA 4
// A water area uses the spline area formula. Its signed distance field is bound to _AreaDistance.
#define LOOGA_FALLOFF_WATER_AREA 5
#define LOOGA_IS_AREA_FALLOFF(shape) ((shape) == LOOGA_FALLOFF_SPLINE_AREA || (shape) == LOOGA_FALLOFF_WATER_AREA)

#define LOOGA_EASING_LINEAR 0
#define LOOGA_EASING_SMOOTHSTEP 1
#define LOOGA_EASING_EASE_IN 2
#define LOOGA_EASING_EASE_OUT 3
#define LOOGA_EASING_EASE_IN_OUT 4

// StampNoise.hlsl defines the LOOGA_NOISE_ type values.
#define LOOGA_NOISE_SPACE_WORLD 0
#define LOOGA_NOISE_SPACE_STAMP 1

int _FalloffShape;
float2 _FalloffRange;
int _FalloffEasing;
Texture2D<float4> _FalloffTexture;
SamplerState sampler_FalloffTexture;
float4 _FalloffTextureChannel;
float2 _FalloffTextureParams;
float4 _FalloffTextureTransform;
// The texture and placement passes define LOOGA_FALLOFF_TEXTURE_MODES. The height passes repeat or clamp the texture as
// its import settings say.
#ifdef LOOGA_FALLOFF_TEXTURE_MODES
int _ClampFalloffTexture;
int _BreakTextureRepeat;
#endif

Texture2D<float4> _AreaDistance;
SamplerState sampler_AreaDistance;
float _AreaRange;
float _AreaBoost;
// Values must agree with StampFalloff.SplineAreaSide.
#define LOOGA_AREA_SIDE_INSIDE 0
#define LOOGA_AREA_SIDE_OUTSIDE 1
#define LOOGA_AREA_SIDE_EDGE 2
// Inside: the weight grows inward from the boost distance. Outside: the weight grows outward from the boost distance.
// Edge: the weight grows toward the spline line from the boost distance, on both sides.
int _AreaSide;

int _UsePaintedArea;
Texture2D<float> _PaintedArea;
SamplerState looga_linear_clamp_sampler;
SamplerState looga_linear_repeat_sampler;
float4x4 _PaintedAreaWorldToLocal;
// Tile position (TileGrid.hlsl) to stamp UV. Row 0 and row 1 give the stamp u and v.
float4x4 _TileToStamp;
// Tile size in metres.
float2 _TerrainSizeXZ;
// Metres for one unit of the noise UV. Must agree with StampMapping.NoiseUnit.
#define LOOGA_NOISE_UNIT 1000.0

int _NoiseType;
int _NoiseSpace;
// x frequency, y amplitude, z offset, w balance.
float4 _NoiseParams;

struct FalloffInput
{
    float2 stampUv;
    // Change of the stamp UV across one sample of the pass in x and z.
    float2 stampUvDx;
    float2 stampUvDy;
    // Tile position, 0 to 1 over the terrain size. See TileGrid.hlsl.
    float2 tileUv;
    // World position / LOOGA_NOISE_UNIT.
    float2 worldNoiseUv;
};

// Widest edge of a box, as a share of the stamp size.
#define LOOGA_BOX_EDGE 0.03

// Stamp UV for one metre on the ground. A stamp that is not square takes the mean of its two sides.
float StampUvPerMetre()
{
    float turn = _TileToStamp._m00 * _TileToStamp._m11 - _TileToStamp._m01 * _TileToStamp._m10;
    return sqrt(abs(turn) / (_TerrainSizeXZ.x * _TerrainSizeXZ.y));
}

// Box edge weight. Inner 1 gives no edge. Smaller values widen the edge up to LOOGA_BOX_EDGE.
float BoxFalloff(float2 stampUv, float inner)
{
    float falloff = 1;
    if (inner != 1)
    {
        float2 edgeDistance = 0.5 - abs(saturate(stampUv) - 0.5);
        float2 weight = smoothstep(edgeDistance, 0, LOOGA_BOX_EDGE * (1 - inner));
        falloff = min(weight.x, weight.y);
    }
    return falloff;
}

// Radial weight. The range gives the inner and outer diameter as a fraction of the stamp size. The noise is in stamp UV.
float RangeFalloff(float2 stampUv, float noise)
{
    float2 radii = saturate(_FalloffRange * 0.5 - max(noise, 0));
    float radius = length(stampUv - 0.5);
    return 1.0 - saturate((radius - radii.x) / max(0.001, radii.y - radii.x));
}

// Turns and scales the falloff texture UV around the stamp centre.
float2 FalloffTextureUv(float2 stampUv)
{
    float2 uv = (stampUv - 0.5) * _FalloffTextureTransform.y;
    float angle = _FalloffTextureTransform.x;
    if (angle != 0)
    {
        float s = sin(angle);
        float c = cos(angle);
        uv = float2(uv.x * c + uv.y * s, uv.y * c - uv.x * s);
    }
    return uv + 0.5 + _FalloffTextureTransform.zw;
}

#ifdef LOOGA_FALLOFF_TEXTURE_MODES
// Two copies of the falloff texture with different shifts, mixed by a slow noise that also selects the shifts. The first
// copy of one step is the second copy of the step before it, so the mix has no edges.
float4 SampleFalloffWithoutRepeat(float2 uv, float2 uvDx, float2 uvDy)
{
    float position = FractalNoise(uv * 0.5, true) * 8;
    float index = floor(position);
    float4 first = _FalloffTexture.SampleGrad(looga_linear_repeat_sampler, uv + sin(float2(3, 7) * index), uvDx, uvDy);
    float4 second = _FalloffTexture.SampleGrad(looga_linear_repeat_sampler, uv + sin(float2(3, 7) * (index + 1)), uvDx,
        uvDy);
    return lerp(first, second, smoothstep(0.3, 0.7, position - index));
}
#endif

// The gradients give the change of the stamp UV across one sample of the pass in x and z.
float TextureFalloff(float2 stampUv, float2 stampUvDx, float2 stampUvDy, float noise)
{
    float2 uv = FalloffTextureUv(stampUv);
    float2 uvDx = FalloffTextureUv(stampUv + stampUvDx) - uv;
    float2 uvDy = FalloffTextureUv(stampUv + stampUvDy) - uv;
    float4 textureValue;
#ifdef LOOGA_FALLOFF_TEXTURE_MODES
    if (_ClampFalloffTexture)
    {
        textureValue = _FalloffTexture.SampleGrad(looga_linear_clamp_sampler, uv, uvDx, uvDy);
    }
    else if (_BreakTextureRepeat)
    {
        textureValue = SampleFalloffWithoutRepeat(uv, uvDx, uvDy);
    }
    else
    {
        textureValue = _FalloffTexture.SampleGrad(looga_linear_repeat_sampler, uv, uvDx, uvDy);
    }
#else
    textureValue = _FalloffTexture.SampleGrad(sampler_FalloffTexture, uv, uvDx, uvDy);
#endif
    float textureSample = dot(textureValue, _FalloffTextureChannel);
    float falloff = textureSample * _FalloffTextureParams.x;
    falloff += _FalloffTextureParams.y * textureSample;
    return falloff * BoxFalloff(stampUv, saturate(_FalloffRange.y - noise));
}

float EaseFalloff(float falloff)
{
    float eased = falloff;
    if (_FalloffEasing == LOOGA_EASING_SMOOTHSTEP) eased = smoothstep(0, 1, falloff);
    else if (_FalloffEasing == LOOGA_EASING_EASE_IN) eased = falloff * falloff;
    else if (_FalloffEasing == LOOGA_EASING_EASE_OUT) eased = 1 - (1 - falloff) * (1 - falloff);
    else if (_FalloffEasing == LOOGA_EASING_EASE_IN_OUT)
    {
        eased = falloff < 0.5 ? 2 * falloff * falloff : 1 - pow(-2 * falloff + 2, 2) / 2;
    }
    return eased;
}

// Area weight before easing. The field is the signed distance in metres (negative inside). The weight is 0 at the
// boost distance and 1 one range further toward the full-weight side.
float AreaWeight(float field, float range)
{
    if (_AreaSide == LOOGA_AREA_SIDE_EDGE) field = abs(field);
    float distance = field - _AreaBoost;
    if (_AreaSide != LOOGA_AREA_SIDE_OUTSIDE) distance *= -1;
    return saturate(distance / max(0.0001, range));
}

// Signed distance to the edge of the spline area or water area in metres, negative inside.
float AreaField(float2 tileUv)
{
    return _AreaDistance.SampleLevel(sampler_AreaDistance, GridUv(_AreaDistance, tileUv), 0).r;
}

float SplineAreaFalloff(float2 tileUv, float noise)
{
    return AreaWeight(AreaField(tileUv), _AreaRange - noise);
}

float PaintedWeight(float2 worldNoiseUv)
{
    float2 world = worldNoiseUv * LOOGA_NOISE_UNIT;
    float3 local = mul(_PaintedAreaWorldToLocal, float4(world.x, 0, world.y, 1)).xyz;
    float2 uv = float2(local.x + 0.5, local.z + 0.5);
    return _PaintedArea.SampleLevel(looga_linear_clamp_sampler, uv, 0);
}

// The noise is in metres. It moves the edge of the shape.
float ShapeFalloff(FalloffInput input, float noise)
{
    float falloff = 1;
    if (_FalloffShape == LOOGA_FALLOFF_BOX)
    {
        falloff = BoxFalloff(input.stampUv, saturate(_FalloffRange.y - noise * StampUvPerMetre() / LOOGA_BOX_EDGE));
    }
    else if (_FalloffShape == LOOGA_FALLOFF_RANGE)
    {
        falloff = RangeFalloff(input.stampUv, noise * StampUvPerMetre());
    }
    else if (_FalloffShape == LOOGA_FALLOFF_TEXTURE)
    {
        falloff = TextureFalloff(input.stampUv, input.stampUvDx, input.stampUvDy,
            noise * StampUvPerMetre() / LOOGA_BOX_EDGE);
    }
    else if (LOOGA_IS_AREA_FALLOFF(_FalloffShape))
    {
        falloff = SplineAreaFalloff(input.tileUv, noise);
    }
    if (_UsePaintedArea)
    {
        falloff *= PaintedWeight(input.worldNoiseUv);
    }
    return EaseFalloff(falloff);
}

// Complete falloff with optional noise in metres. The noise moves the falloff edge only where the first weight is below 1.
// Global ignores easing and noise. A painted area still multiplies it.
float StampFalloff(FalloffInput input)
{
    float falloff = 1;
    if (_FalloffShape == LOOGA_FALLOFF_GLOBAL)
    {
        if (_UsePaintedArea)
        {
            falloff = PaintedWeight(input.worldNoiseUv);
        }
    }
    else
    {
        falloff = ShapeFalloff(input, 0);
        if (_NoiseType == LOOGA_NOISE_FBM)
        {
            float2 noiseUv = _NoiseSpace == LOOGA_NOISE_SPACE_STAMP ? input.stampUv : input.worldNoiseUv;
            falloff = ShapeFalloff(input, NoiseValue(noiseUv, _NoiseParams) * (1 - falloff));
        }
    }
    return falloff;
}

// Falloff of the Sink apply mode of height stamps. The edge noise is in metres. It moves the edge everywhere, in both
// directions and once, so a radial edge moves by the noise value. The FBM and the precise FBM are supported.
float SinkFalloff(FalloffInput input)
{
    float falloff = 1;
    if (_FalloffShape != LOOGA_FALLOFF_GLOBAL)
    {
        float noise = 0;
        if (IsFbmNoise(_NoiseType))
        {
            float2 noiseUv = _NoiseSpace == LOOGA_NOISE_SPACE_STAMP ? input.stampUv : input.worldNoiseUv;
            noise = TypedNoiseValue(_NoiseType, noiseUv, _NoiseParams);
        }
        if (_FalloffShape == LOOGA_FALLOFF_RANGE)
        {
            // RangeFalloff clamps negative noise to 0, so it only moves the edge inward.
            float2 radii = _FalloffRange * 0.5;
            float radius = length(input.stampUv - 0.5) + noise * StampUvPerMetre();
            falloff = 1.0 - saturate((radius - radii.x) / max(0.001, radii.y - radii.x));
            if (_UsePaintedArea)
            {
                falloff *= PaintedWeight(input.worldNoiseUv);
            }
            falloff = EaseFalloff(falloff);
        }
        else
        {
            falloff = ShapeFalloff(input, noise);
        }
    }
    else if (_UsePaintedArea)
    {
        falloff = PaintedWeight(input.worldNoiseUv);
    }
    return falloff;
}

#endif
