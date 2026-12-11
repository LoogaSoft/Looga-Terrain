#ifndef LOOGA_WATER_SHORE_WAVES_INCLUDED
#define LOOGA_WATER_SHORE_WAVES_INCLUDED

// Waves that run onto a shore (shore map) and the waves that spread from the plunge of a fall.

// A wave group that comes to the shore at a point: the height, the horizontal movement and the slope in
// world XZ, the surf foam behind breaking crests (0 to 1), the swash at the water edge (1 when a crest
// arrives, 0 in a trough, 0.5 without shore waves) and the share of the shore waves (0 to 1).
struct ShoreWave
{
    float height;
    float2 offset;
    float2 slope;
    float surf;
    float swash;
    float weight;
    // Rise of the water at the shore from the swash run-up, in meters.
    float runUp;
    // Movement of the water up the shore with the swash, in world XZ meters.
    float2 runUpShift;
    // Weight of the swash band at the water edge, 0 to 1.
    float edge;
    // Unit vector toward the shore in world XZ.
    float2 toShore;
};

// Adds one wave of the group. The phase grows with the arrival time and with the time, so each crest moves
// to smaller arrival times, which is toward the shore. Gerstner movement toward the crests sharpens them.
// The numerator and the denominator of the slope along the wave direction add over the waves.
void AddShoreWave(inout ShoreWave wave, float amplitude, float period, float arrival, float slowness,
    float2 toShore, float phaseShift, float broken, float time, inout float numerator,
    inout float denominator)
{
    // A wave group of five waves: the group height moves with the waves (in shallow water the group speed
    // is the wave speed), so a set of large waves comes in and then smaller ones.
    float omega0 = 2 * PI / period;
    float group = smoothstep(0.15, 0.85, 0.5 + 0.5 * cos((omega0 * (arrival + time) + phaseShift) / 5));
    amplitude *= lerp(0.45, 1, group);
    broken *= group;
    float omega = 2 * PI / period;
    float phase = omega * (arrival + time) + phaseShift;
    float k = omega * slowness;
    float steepness = min(ShoreWaveSteepness, 0.85 / max(amplitude * k, 1e-4));
    float s, c;
    sincos(phase, s, c);
    wave.height += amplitude * c;
    wave.offset += toShore * (steepness * amplitude * s);
    numerator += amplitude * k * s;
    denominator -= steepness * amplitude * k * c;
    // Time since the last crest went past this point. The surf foam rises over a short time behind the crest
    // and then fades, so the foam has soft edges on both sides.
    float age = frac(phase / (2 * PI)) * period;
    float rise = smoothstep(0, 0.12 * period, age);
    wave.surf = max(wave.surf, broken * rise * exp(-age / max(SurfFoamTime, 0.1)));
}

ShoreWave ShoreWaveAt(float2 grid, float time)
{
    ShoreWave wave = (ShoreWave)0;
    wave.swash = 0.5;
    float2 shoreUV = (grid - _ShoreMapRect.xy) * _ShoreMapRect.zw;
    if (_ShoreWaveHeight <= 0 || _ShoreMapRect.z <= 0 || any(shoreUV <= 0) || any(shoreUV >= 1)) return wave;
    // Cubic samples, so the crests and the water edge are smooth curves, not texel polygons.
    float4 field = LoogaSampleCubic(TEXTURE2D_ARGS(_ShoreWaveMap, sampler_ShoreWaveMap), shoreUV);
    float slowness = length(field.yz);
    float2 shore = OceanShore(grid, shoreUV);
    // The field also covers a dry margin next to the water, so the swash does not stop where the bilinear
    // filter of the coarse shore texture reads a dry texel (depth -1) under the real water.
    if (slowness < 1e-5) return wave;

    float2 toShore = field.yz / slowness;
    float depth = max(shore.g, 0);
    // 1 in the water, 0 where the shore texture is fully dry.
    float wet = saturate(shore.g + 1);
    // Full waves near the shore and none past the reach. Where the waves of two shores meet, the field
    // fade removes them.
    wave.weight = (1 - smoothstep(0.5, 1, shore.r / max(ShoreWaveReach, 1))) * field.a;
    // Large slow patches change the wave height along the crests and bend the crests a little.
    // The two samples are turned against each other (0.8 and -1.3 radians), so their tiles do not line up.
    float2 turnedA = float2(0.697 * grid.x - 0.717 * grid.y, 0.717 * grid.x + 0.697 * grid.y);
    float2 turnedB = float2(0.267 * grid.x + 0.964 * grid.y, -0.964 * grid.x + 0.267 * grid.y);
    float variation = SAMPLE_TEXTURE2D_LOD(_FoamDetailMap, sampler_FoamDetailMap,
        turnedA / 260 + time * 0.002, 5).r;
    float phaseShift = LoogaShoreWavePhaseShift(grid);
    // Green's law: the wave grows as its speed falls in shallow water. A wave higher than 0.78 of the depth
    // breaks, so the amplitude stays at 0.39 of the depth and the surplus becomes surf.
    float deepSpeed = 9.81 * _ShoreWavePeriod / (2 * PI);
    float shoaled = 0.5 * _ShoreWaveHeight * lerp(0.6, 1.3, variation) *
        sqrt(clamp(deepSpeed * slowness, 1, 9));
    float limit = 0.39 * depth;
    float amplitude = min(shoaled, limit) * wave.weight;
    // Each crest breaks in segments along its length, not as one even line.
    float segments = smoothstep(0.25, 0.75, SAMPLE_TEXTURE2D_LOD(_FoamDetailMap, sampler_FoamDetailMap,
        turnedB / 55 + time * 0.01, 3).r);
    // The waves break most at the break line, where they first reach the limit. Closer to the shore the
    // broken waves carry less new foam.
    float ratio = shoaled / max(limit, 1e-3);
    float broken = smoothstep(1, 1.4, ratio) * (1 - 0.75 * smoothstep(1.6, 4, ratio)) * wave.weight *
        lerp(0.2, 1, segments) * wet;
    float numerator = 0;
    float denominator = 1;
    // The main wave and a small shorter one that only roughens the surface and makes no surf.
    AddShoreWave(wave, amplitude * 0.8, _ShoreWavePeriod, field.x, slowness, toShore, phaseShift, broken,
        time, numerator, denominator);
    AddShoreWave(wave, amplitude * 0.25, _ShoreWavePeriod * 0.73, field.x, slowness, toShore,
        phaseShift * 1.7 + 2.1, 0, time, numerator, denominator);
    wave.slope = toShore * (numerator / max(denominator, 0.15));
    // The swash keeps a part of its movement where the waves of two shores meet, so the shore foam there
    // does not stop. The direction of the field still changes smoothly there.
    float swashWeight = (1 - smoothstep(0.5, 1, shore.r / max(ShoreWaveReach, 1))) *
        LoogaSwashFieldWeight(field.a);
    // Swash at the water edge (arrival time 0): after each crest the water runs up the beach over 30 % of
    // the period and drains back more slowly. The larger waves of a group run up farther.
    // The terrain wets the ground with the same timing (LoogaShoreSwash.hlsl).
    // The swash follows the arrival time at the water edge, so it starts when the crest gets there. With
    // swell the crests reach the parts of a beach at different times. The point the distance to the edge
    // toward the shore is on the edge or on its dry margin, where the field holds the edge time. Its
    // bilinear sample matches the terrain wetness, which reads the same field (LoogaShoreSwash.hlsl).
    float2 edgeUV = (grid + toShore * max(shore.r, 0) - _ShoreMapRect.xy) * _ShoreMapRect.zw;
    float edgeArrival = SAMPLE_TEXTURE2D_LOD(_ShoreWaveMap, sampler_ShoreWaveMap, edgeUV, 0).r;
    float edgePhase = LoogaSwashEdgePhase(grid, time + edgeArrival, _ShoreWavePeriod);
    float runUp = LoogaSwashRunUp(frac(edgePhase / (2 * PI)));
    // The water rises in a band from the dry margin to 25 m from the edge.
    float swashZone = LoogaSwashDryZone(shore.r) * (1 - smoothstep(4, 25, shore.r));
    wave.runUp = _SwashHeight * LoogaSwashWaveScale(grid, edgePhase) * runUp * swashWeight * swashZone;
    wave.edge = _SwashHeight > 0 ? swashZone : 0;
    wave.swash = lerp(0.5, runUp, swashWeight);
    // The water surface moves up the shore and back with the run-up, so its ripples and its foam move
    // together.
    wave.runUpShift = toShore * ((runUp - 0.5) * 4 * swashWeight * swashZone);
    wave.toShore = toShore;
    return wave;
}

// The waves that run out from the plunge of a fall at a point: the slope in world XZ and the foam on the crests (0 to
// 1).
struct PlungeWave
{
    float2 slope;
    half foam;
};

// Below a plunge the water is a short-crested chop, not a train of long crests. Four wave trains run out from the
// plunge at different angles and lengths, in the coordinates of the plunge wave field: the time from the plunge
// lines (outward) and the distance along them (across). These coordinates follow the plunge, so the crests turn
// around its ends and the shore, and they are exact far from the world origin. Foam forms where the crests add up
// high, so it comes in irregular patches that move out with the waves and change their shape. footprint: the size of
// a pixel on the water, in metres. Where it gets near the width of a whitecap, the whitecaps widen and fade, so far
// away they do not draw thin, hard lines.
PlungeWave PlungeWaveAt(float2 grid, float footprint)
{
    PlungeWave wave = (PlungeWave)0;
    float2 shoreUV = (grid - _ShoreMapRect.xy) * _ShoreMapRect.zw;
    if (_PlungeWaveHeight <= 0 || _ShoreMapRect.z <= 0 || any(shoreUV <= 0) || any(shoreUV >= 1)) return wave;
    // Cubic samples, so the crests are smooth curves, not texel polygons.
    float4 field = LoogaSampleCubic(TEXTURE2D_ARGS(_PlungeWaveMap, sampler_ShoreMap), shoreUV);
    float slowness = length(field.yz);
    if (slowness < 1e-5 || field.a <= 0) return wave;

    float2 outward = -field.yz / slowness;
    float period = max(_PlungeWavePeriod, 0.5);
    // Distance from the plunge: the time at the deep water speed of the period.
    float travelled = field.x * 9.81 * period / (2 * PI);
    float reach = travelled / max(PlungeWaveReach, 1);
    float fade = exp(-1.5 * reach) * (1 - smoothstep(0.6, 1, reach)) * field.a;
    if (fade <= 0.001) return wave;

    // The distance along the plunge lines and the direction in which it grows.
    float along = SAMPLE_TEXTURE2D_LOD(_PlungeAlongMap, sampler_ShoreMap, shoreUV, 0).r;
    float2 across = float2(-outward.y, outward.x);
    float alongNext = SAMPLE_TEXTURE2D_LOD(_PlungeAlongMap, sampler_ShoreMap,
        shoreUV + across * 2 * _ShoreMapRect.zw, 0).r;
    float2 alongDirection = alongNext >= along ? across : -across;
    // A broad noise bends the crests a little and drifts slowly. Groups of five waves rise and fall.
    float2 turned = float2(0.267 * grid.x + 0.964 * grid.y, -0.964 * grid.x + 0.267 * grid.y);
    float arrival = field.x + (LoogaFoamNoise(turned / 38 + _Time.y * 0.015).x - 0.5) * 0.5 * period;
    float group = smoothstep(0.15, 0.85, 0.5 + 0.5 * cos(2 * PI * (WaterClockPhase(0.2 / period) -
        arrival * 0.2 / period)));

    float height = 0;
    float total = 0;
    float2 slope = 0;
    float mainPhase = 0;
    [unroll] for (int index = 0; index < 4; index++)
    {
        float wavePeriod = period * PlungeChopPeriods[index];
        float waveLength = wavePeriod / slowness;
        float s, c;
        sincos(PlungeChopAngles[index], s, c);
        // A slow noise shifts the phase of each train by up to about 1.5 radians. It breaks the crests also past the
        // ends of the plunge lines, where the along distance does not change and the trains would line up in rings.
        float wobble = 3 * (LoogaFoamNoise(grid / 23 + PlungeChopPhases[index] * 71).x - 0.5);
        float phase = 2 * PI * (WaterClockPhase(1 / wavePeriod) - c * arrival / wavePeriod - s * along / waveLength +
            PlungeChopPhases[index]) + wobble;
        float sinePhase, cosinePhase;
        sincos(phase, sinePhase, cosinePhase);
        if (index == 0) mainPhase = phase;
        float weight = PlungeChopHeights[index];
        height += weight * cosinePhase;
        total += weight;
        slope += (weight * 2 * PI / waveLength * sinePhase) * (c * outward + s * alongDirection);
    }
    height /= total;
    wave.slope = slope * (_PlungeWaveHeight * fade * lerp(0.5, 1, group) / total);
    // Whitecaps: foam in a band just behind the crests of the main wave train, where the sum of all trains is high.
    // The sum cuts the band into short pieces along the crests that grow, move and fade, so the foam comes in
    // short streaks along the crests, not in round spots at the highest points. Near the plunge lower crests break.
    float threshold = lerp(0.1, 0.4, saturate(reach * 2.5));
    half far = smoothstep(PlungeFoamNearPixel, PlungeFoamFarPixel, footprint);
    half band = smoothstep(lerp(0.55, 0.15, far), 0.95, 0.5 + 0.5 * cos(mainPhase - 0.5));
    half crests = band * smoothstep(threshold, threshold + lerp(0.4, 0.8, far), height) * lerp(1, 0.12, far);
    // Past the ends of the plunge lines the along distance does not change, and the trains run out in rings. The
    // whitecaps stay where the along distance grows (about 1 m per metre across).
    crests *= smoothstep(0.2, 0.7, abs(alongNext - along) * 0.5);
    half patches = LoogaFoamNoise(grid / 7 + 5.3).y;
    float foam = PlungeFoam * fade * crests * lerp(0.5, 1, group) * lerp(0.4, 1, patches);
    // Soft limit: dense foam stays below full white, so the patches keep soft edges.
    wave.foam = 1 - exp(-2 * foam);
    return wave;
}

#endif
