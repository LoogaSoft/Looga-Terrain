#ifndef LOOGA_STAMP_FILTERS_INCLUDED
#define LOOGA_STAMP_FILTERS_INCLUDED

// Position and filters of the texture, clear, object and detail stamps. Every value comes from the tile position
// (TileGrid.hlsl), so a stamp has the same weight at the same world position in every pass and on both sides of a tile
// edge.

#define LOOGA_FALLOFF_TEXTURE_MODES
#include "StampFalloff.hlsl"
#include "TextureStampCore.hlsl"
#include "WaterFilter.hlsl"
#include "TerrainFieldFilter.hlsl"

// Values must agree with StampNoiseOperation in StampWeightNoise.cs.
#define LOOGA_NOISE_ADD 0
#define LOOGA_NOISE_SUBTRACT 1
#define LOOGA_NOISE_MULTIPLY 2
#define LOOGA_NOISE_MULTIPLY_ONE_PLUS 3
#define LOOGA_NOISE_MIN 4

// Noise UV = tile position * zw + xy, the world position / LOOGA_NOISE_UNIT.
float4 _NoiseTransform;
// Distance between two samples of the pass, as a tile position.
float2 _SampleStep;
float _Weight;

// Weight noise of a type from StampNoise.hlsl. Parameters: x frequency, y amplitude, z offset, w balance. Texture: x, y
// scale and z, w offset.
int _WeightNoiseType;
int _WeightNoiseSpace;
float4 _WeightNoiseParams;
Texture2D<float4> _WeightNoiseTexture;
float4 _WeightNoiseScaleOffset;
float4 _WeightNoiseChannel;
int _Weight2NoiseType;
int _Weight2NoiseSpace;
float4 _Weight2NoiseParams;
Texture2D<float4> _Weight2NoiseTexture;
float4 _Weight2NoiseScaleOffset;
float4 _Weight2NoiseChannel;
int _Weight2NoiseOperation;

// Height filter. Range and smoothness are in heightmap texture units (metres / real height).
int _UseHeightFilter;
float2 _HeightFilterRange;
float2 _HeightFilterSmoothness;
float _HeightFilterWeight;
int _HeightFilterNoiseType;
float4 _HeightFilterNoiseParams;
float _RealHeight;
Texture2D<float> _Heightmap;
// Slope filter. Range and smoothness are in radians.
int _UseSlopeFilter;
float2 _SlopeFilterRange;
float2 _SlopeFilterSmoothness;
float _SlopeFilterWeight;
int _SlopeFilterNoiseType;
float4 _SlopeFilterNoiseParams;
// Steepness of the tile in radians, on the heightmap samples (TerrainFieldMaps.GetSteepness).
Texture2D<float> _Steepness;
float _SlopeFilterReach;
int _SlopeFilterReachFade;
// Texture filter: layer and weight maps of the tile before the edge copy.
Texture2D<float4> _LayerMap;
Texture2D<float4> _WeightMap;
int _UseTextureFilter;
float4 _TextureLayerWeights[32];

FalloffInput StampPosition(float2 tilePosition)
{
    FalloffInput position;
    position.tileUv = tilePosition;
    position.stampUv = mul(_TileToStamp, float4(tilePosition, 0, 1)).xy;
    position.stampUvDx = _TileToStamp._m00_m10 * _SampleStep.x;
    position.stampUvDy = _TileToStamp._m01_m11 * _SampleStep.y;
    position.worldNoiseUv = tilePosition * _NoiseTransform.zw + _NoiseTransform.xy;
    return position;
}

// Box and texture stamps end at the border of the stamp.
float FilterFalloff(FalloffInput position)
{
    float falloff = StampFalloff(position);
    if (_FalloffShape == LOOGA_FALLOFF_BOX || _FalloffShape == LOOGA_FALLOFF_TEXTURE)
    {
        falloff *= InsideStamp(position.stampUv) ? 1 : 0;
    }
    return falloff;
}

float WeightNoiseTexture(Texture2D<float4> noiseTexture, FalloffInput position, int space, float4 scaleOffset,
    float4 channel, float4 parameters)
{
    float2 uv = position.worldNoiseUv;
    float2 uvDx = float2(_NoiseTransform.z * _SampleStep.x, 0);
    float2 uvDy = float2(0, _NoiseTransform.w * _SampleStep.y);
    if (space == LOOGA_NOISE_SPACE_STAMP)
    {
        uv = position.stampUv;
        uvDx = position.stampUvDx;
        uvDy = position.stampUvDy;
    }
    float4 value = noiseTexture.SampleGrad(looga_linear_repeat_sampler, uv * scaleOffset.xy + scaleOffset.zw,
        uvDx * scaleOffset.xy, uvDy * scaleOffset.xy);
    return dot(value, channel) * parameters.y + parameters.w;
}

// 1 + first noise, then the second noise combined by its operation.
float FilterWeightNoise(FalloffInput position)
{
    float2 uv0 = _WeightNoiseSpace == LOOGA_NOISE_SPACE_STAMP ? position.stampUv : position.worldNoiseUv;
    float2 uv1 = _Weight2NoiseSpace == LOOGA_NOISE_SPACE_STAMP ? position.stampUv : position.worldNoiseUv;
    float result = 1;
    if (_WeightNoiseType == LOOGA_NOISE_TEXTURE)
    {
        result = WeightNoiseTexture(_WeightNoiseTexture, position, _WeightNoiseSpace, _WeightNoiseScaleOffset,
            _WeightNoiseChannel, _WeightNoiseParams);
    }
    else if (_WeightNoiseType != LOOGA_NOISE_NONE)
    {
        result = 1 + TypedNoiseValue(_WeightNoiseType, uv0, _WeightNoiseParams);
    }
    if (_Weight2NoiseType == LOOGA_NOISE_NONE) return result;
    float result2;
    if (_Weight2NoiseType == LOOGA_NOISE_TEXTURE)
    {
        result2 = WeightNoiseTexture(_Weight2NoiseTexture, position, _Weight2NoiseSpace, _Weight2NoiseScaleOffset,
            _Weight2NoiseChannel, _Weight2NoiseParams);
    }
    else
    {
        result2 = TypedNoiseValue(_Weight2NoiseType, uv1, _Weight2NoiseParams);
    }
    if (_Weight2NoiseOperation == LOOGA_NOISE_ADD)
    {
        result += result2;
    }
    else if (_Weight2NoiseOperation == LOOGA_NOISE_SUBTRACT)
    {
        result -= result2;
    }
    else if (_Weight2NoiseOperation == LOOGA_NOISE_MULTIPLY)
    {
        result *= result2;
    }
    else if (_Weight2NoiseOperation == LOOGA_NOISE_MULTIPLY_ONE_PLUS)
    {
        result *= 1 + result2;
    }
    else if (_Weight2NoiseOperation == LOOGA_NOISE_MIN)
    {
        result = min(result, result2);
    }
    else
    {
        result = max(result, result2);
    }
    return result;
}

// Ground height at a tile position in heightmap units. Positions past the tile edge take the edge height.
float GroundHeight(float2 tilePosition)
{
    return _Heightmap.SampleLevel(looga_linear_clamp_sampler, GridUv(_Heightmap, tilePosition), 0);
}

float GroundSteepness(float2 tilePosition)
{
    return _Steepness.SampleLevel(looga_linear_clamp_sampler, GridUv(_Steepness, tilePosition), 0);
}

// Steepness of the nearest height sample. A mix of samples would hide a narrow steep face from the search below.
float SampleSteepness(float2 tilePosition)
{
    float2 size;
    _Steepness.GetDimensions(size.x, size.y);
    return _Steepness.Load(int3(round(saturate(tilePosition) * (size - 1)), 0));
}

// Upward direction of the ground, from height differences over one heightmap sample to each side.
float3 GroundNormal(float2 tilePosition)
{
    float2 size;
    _Heightmap.GetDimensions(size.x, size.y);
    float2 minimum = saturate(tilePosition - 1 / (size - 1));
    float2 maximum = saturate(tilePosition + 1 / (size - 1));
    float2 gradient;
    gradient.x = GroundHeight(float2(maximum.x, tilePosition.y)) - GroundHeight(float2(minimum.x, tilePosition.y));
    gradient.y = GroundHeight(float2(tilePosition.x, maximum.y)) - GroundHeight(float2(tilePosition.x, minimum.y));
    gradient *= _RealHeight / (max(maximum - minimum, 1e-6) * _TerrainSizeXZ);
    return normalize(float3(-gradient.x, 1, -gradient.y));
}

// Rings of samples for the reach fade. Each ring counts for less of its steepness than the ring inside it.
#define SLOPE_FADE_RINGS 6
// Height in metres that a sample must rise over the point to count fully in the reach fade.
#define SLOPE_FADE_RISE 2.0

// The steepest ground within _SlopeFilterReach metres: eight directions at the full and at half the reach. With the
// reach fade, the steepness of a ring moves the value only by the share 1 - (ring distance - one step) / reach, so the
// value falls off from a steep face over the reach instead of ending at a hard line. Only ground that rises over the
// point counts, so the value falls off toward the foot of a face and not along its top.
float GroundSteepnessWithin(float2 uv)
{
    float steepness = GroundSteepness(uv);
    if (_SlopeFilterReach <= 0) return steepness;
    float2 reach = _SlopeFilterReach / _TerrainSizeXZ;
    if (_SlopeFilterReachFade)
    {
        float local = steepness;
        float here = GroundHeight(uv) * _RealHeight;
        [loop]
        for (int ring = 1; ring <= SLOPE_FADE_RINGS; ring++)
        {
            float share = (float)ring / SLOPE_FADE_RINGS;
            float weight = 1 - share + 1.0 / SLOPE_FADE_RINGS;
            // Odd rings turn half a direction step, so the directions of two rings fill each other's gaps.
            float turn = (ring & 1) * (LOOGA_PI / 8);
            [unroll]
            for (int direction = 0; direction < 8; direction++)
            {
                float angle = direction * (LOOGA_PI / 4) + turn;
                float2 at = uv + float2(cos(angle), sin(angle)) * reach * share;
                float rise = saturate((GroundHeight(at) * _RealHeight - here) / SLOPE_FADE_RISE);
                steepness = max(steepness, lerp(local, GroundSteepness(at), weight * rise));
            }
        }
        return steepness;
    }
    steepness = SampleSteepness(uv);
    [unroll]
    for (int direction = 0; direction < 8; direction++)
    {
        float angle = direction * (LOOGA_PI / 4);
        float2 offset = float2(cos(angle), sin(angle)) * reach;
        steepness = max(steepness, SampleSteepness(uv + offset));
        steepness = max(steepness, SampleSteepness(uv + offset * 0.5));
    }
    return steepness;
}

// Texture filter: each of the four strongest layers of a map texel removes (x * weight) + (z * weight) * y.
float TextureMaskOf(int2 texel)
{
    float4 indices = round(_LayerMap.Load(int3(texel, 0)) * LAYER_INDEX_SCALE);
    float4 weights = _WeightMap.Load(int3(texel, 0));
    float textureMask = 1;
    [unroll]
    for (int layer = 0; layer < 4; ++layer)
    {
        float3 values = _TextureLayerWeights[clamp((int)indices[layer], 0, 31)].xyz;
        textureMask -= (values.x + values.z * values.y) * weights[layer];
    }
    return saturate(textureMask);
}

// The map holds layer numbers, which have no value between two texels. So the four nearest texels are measured, and
// their results are mixed.
float TextureMask(float2 tilePosition)
{
    if (!_UseTextureFilter) return 1;
    int2 size;
    _LayerMap.GetDimensions(size.x, size.y);
    float2 texel = saturate(tilePosition) * (size - 1);
    int2 low = (int2)texel;
    int2 high = min(low + 1, size - 1);
    float2 blend = texel - low;
    return lerp(lerp(TextureMaskOf(low), TextureMaskOf(int2(high.x, low.y)), blend.x),
        lerp(TextureMaskOf(int2(low.x, high.y)), TextureMaskOf(high), blend.x), blend.y);
}

// Filters, then falloff, then the stamp weight: the weight before the spawn test.
float FilterWeight(FalloffInput position)
{
    float2 noiseUv = position.worldNoiseUv;
    float result = FilterWeightNoise(position);
    float height = GroundHeight(position.tileUv);
    if (_UseHeightFilter)
    {
        float filtered = height;
        if (_HeightFilterNoiseType == LOOGA_NOISE_FBM)
        {
            filtered += NoiseValue(noiseUv, _HeightFilterNoiseParams) / _RealHeight;
        }
        result *= lerp(1, RangeWeight(_HeightFilterRange, _HeightFilterSmoothness, filtered), _HeightFilterWeight);
    }
    if (_UseSlopeFilter)
    {
        float slope = GroundSteepnessWithin(position.tileUv);
        if (_SlopeFilterNoiseType == LOOGA_NOISE_FBM)
        {
            slope += NoiseValue(noiseUv, _SlopeFilterNoiseParams);
        }
        result *= lerp(1, RangeWeight(_SlopeFilterRange, _SlopeFilterSmoothness, slope), _SlopeFilterWeight);
    }
    if (_UseWaterFilter)
    {
        result *= WaterFilterWeight(position.tileUv, noiseUv, height);
    }
    result *= FieldFilterWeight(position.tileUv, noiseUv);
    return result * _Weight * FilterFalloff(position);
}

#endif
