#ifndef LOOGA_WATER_FLOW_INCLUDED
#define LOOGA_WATER_FLOW_INCLUDED

// The moving surface detail of lakes and rivers: flow-map phases (two texture copies that slide along
// the flow and blend), the tiling detail normals, the far flow layer, the wind waves and the calm wind slicks.

// Wind waves do not cross fast water in a fixed pattern. They fade with the flow speed and with the
// turbulence of the flow regime.
float FlowWaveWeight(float2 flow, float turbulence)
{
    float calmSpeed = _WaveCalmSpeed > 0 ? _WaveCalmSpeed : _FastSpeed;
    float range = max(calmSpeed - _WaveCalmStart, 0.01);
    float calming = max(saturate((length(flow) - _WaveCalmStart) / range),
        turbulence * RegimeTurbulence);
    return 1 - FlowWaveDamping * calming;
}

// Boiling surface of fast water: x = height in meters, yz = its gradient in world XZ. A current over the
// turbulence start speed gets boils of two sizes and rates. Calm water and materials without turbulence get
// none. Shallow water boils less (full height from BoilFullDepth), so the troughs do not show the ground.
float3 Turbulence(float2 grid, float2 flow, float turbulence, float time)
{
    float full = max(TurbulenceFull, TurbulenceStart + 0.01);
    float strength = max(_Turbulence * smoothstep(TurbulenceStart, full, length(flow)),
        RegimeBoils * turbulence);
    float3 boils = 0;
    [branch] if (strength > 0)
    {
        strength *= saturate(OceanWaterDepth(grid) / BoilFullDepth);
        boils = LoogaBoils(grid, time);
    }
    return boils * strength;
}

// Slopes (dx / dy, dz / dy) of a tangent space normal sample that projects from above.
float2 DetailSlope(float2 uv, float strength)
{
    half3 normal = UnpackNormal(SAMPLE_TEXTURE2D(_NormalMap, sampler_NormalMap, uv));
    return normal.xy / max(normal.z, 0.2) * strength;
}

// Two texture offsets along the flow, half a cycle apart, and their blend weights. An offset restarts at
// the end of its cycle, while its weight is 0. The phase varies over the surface, so no pulse is visible.
struct FlowPhases
{
    float2 offset0;
    float2 offset1;
    float weight0;
    float weight1;
};

FlowPhases GetFlowPhases(float2 flow, float2 grid, float time, float cycle)
{
    // Smooth noise: the offset changes by the flow times the cycle for each unit of phase, so a grainy
    // phase (the foam mask texture) tore the textures into streaks along a fast flow.
    float jitter = LoogaFoamNoise(grid / FlowJitterSize).x;
    float phase0 = frac(time / cycle + jitter);
    float phase1 = frac(phase0 + 0.5);
    FlowPhases phases;
    phases.offset0 = flow * ((phase0 - 0.5) * cycle);
    phases.offset1 = flow * ((phase1 - 0.5) * cycle);
    phases.weight0 = 1 - abs(1 - 2 * phase0);
    phases.weight1 = 1 - phases.weight0;
    return phases;
}

// Two flow phase pairs for textures of a size: the cycle halves for each step of speed, so the texture moves
// at most about half a tile per cycle and never fades in place. The two pairs are the cycle lengths around
// the needed one, and the blend moves between them smoothly over the surface.
struct FastPhases
{
    FlowPhases slow;
    FlowPhases fast;
    float blend;
};

FastPhases GetFastPhases(float2 flow, float2 grid, float time, float cycle, float size)
{
    float level = clamp(log2(max(length(flow) * cycle / (0.5 * size), 1)), 0, 5);
    float slowCycle = cycle * exp2(-floor(level));
    FastPhases phases;
    phases.slow = GetFlowPhases(flow, grid, time, slowCycle);
    phases.fast = GetFlowPhases(flow, grid, time, slowCycle * 0.5);
    phases.blend = frac(level);
    return phases;
}

// Each layer turns its texture by its own angle, so the tile grids of the layers never line up. The slope
// turns back into world XZ.
float2 FlowDetailSlope(float2 grid, FlowPhases phases, float2 drift, float size, float strength,
    float angle)
{
    float2 slope = DetailSlope(Rotate(grid - phases.offset0 + drift, angle) / size, strength) *
        phases.weight0;
    slope += DetailSlope(Rotate(grid - phases.offset1 + drift, angle) / size, strength) * phases.weight1;
    return Rotate(slope, -angle);
}

float2 FastDetailSlope(float2 grid, FastPhases phases, float2 drift, float size, float strength, float angle)
{
    float2 slope = FlowDetailSlope(grid, phases.slow, drift, size, strength, angle);
    [branch] if (phases.blend > 0.01)
    {
        slope = lerp(slope, FlowDetailSlope(grid, phases.fast, drift, size, strength, angle), phases.blend);
    }
    return slope;
}

// One size of the far flow layer, with a flow cycle that fits the size (FarFlowTravel).
float2 FarFlowOctave(float2 grid, float2 flow, float time, float size, float strength)
{
    float cycle = clamp(FarFlowTravel * size / max(length(flow), 0.01), FarFlowCycle.x, FarFlowCycle.y);
    FlowPhases phases = GetFlowPhases(flow, grid, time, cycle);
    return FlowDetailSlope(grid, phases, 0, size, strength, 1.13);
}

// Far flow layer: a large copy of detail A that doubles its size each time the view distance doubles past
// FarFlowDistance, so it stays about the same size on the screen. Two sizes blend by the distance. It moves with the
// flow times the Far Flow Speed scale.
float2 FarFlowSlope(float2 grid, float2 flow, float time, float distance, float strength)
{
    float octave = log2(max(distance / FarFlowDistance, 1));
    float size = DetailSizeA * FarDetailScale * exp2(floor(octave));
    float2 farFlow = flow * _FarFlowSpeed;
    float2 slope = FarFlowOctave(grid, farFlow, time, size, strength);
    float blend = frac(octave);
    [branch] if (blend > 0.01)
    {
        slope = lerp(slope, FarFlowOctave(grid, farFlow, time, size * 2, strength), blend);
    }
    return slope;
}

// Slope variance of a detail layer that the texture filter averages away: the detail smaller than the pixel
// footprint (meters). The light lobe gets this variance, so sub-pixel ripples widen the reflection instead of
// flickering (LEAN mapping, Olano and Baker 2010; Bruneton et al. 2010). The normal map loses its variance as
// 1 - exp(-footprint / correlation length), which fits the measured mips. The flow phase weights are left out, so the
// variance does not pulse with the flow cycle.
float DetailLostVariance(float footprint, float size, float strength)
{
    float lost = 1 - exp(-footprint / (size * max(_DetailVariance.y, 1e-5)));
    return _DetailVariance.x * strength * strength * lost;
}

// Lost slope variance of the far flow layer (see FarFlowSlope).
float FarFlowLostVariance(float footprint, float distance, float strength)
{
    float octave = log2(max(distance / FarFlowDistance, 1));
    float size = DetailSizeA * FarDetailScale * exp2(floor(octave));
    float blend = frac(octave);
    return Sq(1 - blend) * DetailLostVariance(footprint, size, strength) +
        Sq(blend) * DetailLostVariance(footprint, size * 2, strength);
}

// Smooth large-scale offsets, -1 to 1, from two turned samples of the foam mask.
float2 WaveWarp(float2 grid)
{
    float2 uv = grid / max(WaveWarpSize, 1);
    float a = SAMPLE_TEXTURE2D(_FoamMap, sampler_FoamMap, Rotate(uv, 0.7)).r;
    float b = SAMPLE_TEXTURE2D(_FoamMap, sampler_FoamMap, Rotate(uv, -1.9) * 0.71 + 0.33).r;
    return float2(a, b) * 2 - 1;
}

// lostVariance gets the slope variance of the part of the wave that the pixel fade removes: the slope of a wave is
// steepness x cos(phase), so its mean square is steepness^2 / 2.
// The fold tangent and binormal get the wave for the screen-space reflection lookup. The lookup moves by the slope
// times foldScale pixels. A wave whose move changes faster than ReflectionFoldLimit pixels per pixel across the screen
// folds the reflected image (neighbouring pixels read crossed points, which flicker as the wave moves), so it gets
// only the share that stays below the limit.
void AddWarpedWave(float4 wave, float2 grid, float2 warp, float angle, float time, float pixelSize, float foldScale,
    float calm, inout float3 offset, inout float3 tangent, inout float3 binormal, inout float crest,
    inout float lostVariance, inout float3 foldTangent, inout float3 foldBinormal)
{
    float2 shifted = grid + Rotate(warp, angle) * (WaveWarpStrength * wave.w);
    float weight = LoogaWavePixelWeight(wave.w, pixelSize);
    LoogaGerstnerWave(wave, shifted, time, _WaveScale, weight * calm, offset, tangent, binormal, crest);
    lostVariance += 0.5 * Sq(wave.z * _WaveScale * calm) * (1 - weight * weight);
    // Move amplitude and wavelength in pixels: the move changes by amplitude x 2 pi / wavelength per pixel.
    float movePixels = wave.z * _WaveScale * weight * calm * foldScale;
    float lengthPixels = wave.w / max(pixelSize, 1e-4);
    float fold = saturate(ReflectionFoldLimit * lengthPixels / max(6.2831853 * movePixels, 1e-4));
    float3 unusedOffset = 0;
    float unusedCrest = 0;
    LoogaGerstnerWave(wave, shifted, time, _WaveScale, weight * calm * fold, unusedOffset, foldTangent, foldBinormal,
        unusedCrest);
}

// Wave normal and crest height (-1 to 1) at a pixel. Waves shorter than a few pixels fade out, and a
// large-scale warp shifts each wave differently, so far water shows no regular pattern. The strength
// scales the normal tilt. lostVariance is the slope variance of the faded waves (see DetailLostVariance).
// reflectionNormal is the normal for the screen-space reflection lookup, without the waves that would fold it.
half3 WaveNormal(float2 grid, float time, float strength, float calm, out float crest, out float lostVariance,
    out half3 reflectionNormal)
{
    float pixelSize = max(length(ddx(grid)), length(ddy(grid)));
    float2 warp = WaveWarp(grid);
    float3 offset = 0;
    float3 tangent = float3(1, 0, 0);
    float3 binormal = float3(0, 0, 1);
    float3 foldTangent = float3(1, 0, 0);
    float3 foldBinormal = float3(0, 0, 1);
    // Pixels that the lookup moves per unit of slope (see LoogaWaterLighting.hlsl, a share of the screen).
    float foldScale = _ScreenReflectionDistortion * strength * max(_ScreenParams.x, _ScreenParams.y);
    crest = 0;
    lostVariance = 0;
    AddWarpedWave(_WaveA, grid, warp, 0, time, pixelSize, foldScale, calm, offset, tangent, binormal, crest,
        lostVariance, foldTangent, foldBinormal);
    AddWarpedWave(WaveB, grid, warp, 1.7, time, pixelSize, foldScale, calm, offset, tangent, binormal, crest,
        lostVariance, foldTangent, foldBinormal);
    AddWarpedWave(_WaveC, grid, warp, 3.1, time, pixelSize, foldScale, calm, offset, tangent, binormal, crest,
        lostVariance, foldTangent, foldBinormal);
    AddWarpedWave(_WaveD, grid, warp, 4.6, time, pixelSize, foldScale, calm, offset, tangent, binormal, crest,
        lostVariance, foldTangent, foldBinormal);
    lostVariance *= strength * strength;
    half3 foldNormal = normalize(cross(foldBinormal, foldTangent));
    reflectionNormal = normalize(half3(foldNormal.x * strength, foldNormal.y, foldNormal.z * strength));
    float totalSteepness = (_WaveA.z + WaveB.z + _WaveC.z + _WaveD.z) * _WaveScale;
    crest /= max(totalSteepness, 1e-4);
    half3 normal = normalize(cross(binormal, tangent));
    return normalize(half3(normal.x * strength, normal.y, normal.z * strength));
}

// 0 = calm patch, 1 = rough patch. Two turned octaves of the foam mask on a large scale.
float WindSlickAt(float2 grid)
{
    float2 uv = Rotate(grid, 0.31) / max(SlickSize, 1);
    float mask = 0.6 * SAMPLE_TEXTURE2D(_FoamMap, sampler_FoamMap, uv).r;
    mask += 0.4 * SAMPLE_TEXTURE2D(_FoamMap, sampler_FoamMap, Rotate(uv, -0.83) * 2.3 + 0.41).r;
    return smoothstep(0.3, 0.7, mask);
}

// The slicks move with the flow. On the ocean they also drift with the wind. Inland they stay in place on still
// water: a drift in one direction made the whole lake march one way.
float WindSlick(float2 grid, float2 flow, float fast, float time, bool windDrift)
{
    float2 wind = windDrift ? float2(0.7, 0.4) * time * (1 - fast) : 0;
    FlowPhases phases = GetFlowPhases(flow, grid, time, max(_FlowCycle, 0.1) * 6);
    return WindSlickAt(grid + wind - phases.offset0) * phases.weight0 +
        WindSlickAt(grid + wind - phases.offset1) * phases.weight1;
}

#endif
