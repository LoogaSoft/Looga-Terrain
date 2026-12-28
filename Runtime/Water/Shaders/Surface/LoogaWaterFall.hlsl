#ifndef LOOGA_WATER_FALL_INCLUDED
#define LOOGA_WATER_FALL_INCLUDED

// Sheets of falling water (keyword _WATER_FALL): the sheet shape, its foam and air, and its light.

#if defined(_WATER_FALL)
TEXTURE2D(_FallHeightMap);
TEXTURE2D(_FallNormalMap);
TEXTURE2D(_FallFoamMask);
TEXTURE2D(_FallNoiseMap);
TEXTURE2D(_FallPoolFoamMap);
// All fall textures use the sampler of the noise texture, which every fall stage reads: the ocean and the body
// textures use most of the 16 sampler slots.
SAMPLER(sampler_FallNoiseMap);

// The foam shell of a sheet that ends in water fades out over this many times End Pin from its end.
static const float ShellEndFade = 1.0;

// A broad, smooth noise from a small mip of the noise texture: about a third of a texture tile per feature.
// The noise texture is a fine foam mask, so its small mips hold values from about 0.1 to 0.4 (median 0.24),
// and the result is spread over 0 to 1.
float FallBroadNoise(float2 uv, float mip)
{
    return smoothstep(0.1, 0.38, SAMPLE_TEXTURE2D_LOD(_FallNoiseMap, sampler_FallNoiseMap, uv, mip).r);
}

// Clump field from 0 (hollow) to 1 (top of a clump), across the flow (meters) and along it in travel time. It
// moves exactly with the water. Two turned octaves of the broad noise, so the clumps are round and soft.
float FallClump(float across, float travel)
{
    float period = max(FallClumpPeriod, 0.01);
    float x = across / max(FallClumpSize, 0.1);
    float2 first = float2(x * 0.33, travel * 0.33 / period - WaterClockPhase(0.33 / period)) + 0.13;
    float2 second = float2(travel * 0.66 / period - WaterClockPhase(0.66 / period), -x * 0.66) + 0.71;
    return 0.7 * FallBroadNoise(first, 7) + 0.3 * FallBroadNoise(second, 7);
}

// Only the broad octave of the clump field. The vertices follow it, so the surface swells smoothly. Finer
// detail than the mesh grid would turn into spikes.
float FallBroadClump(float across, float travel)
{
    float period = max(FallClumpPeriod, 0.01);
    float x = across / max(FallClumpSize, 0.1);
    return FallBroadNoise(float2(x * 0.33, travel * 0.33 / period - WaterClockPhase(0.33 / period)) + 0.13, 7);
}

// Clump movement in meters: it grows down the drop and fades out over the pool.
float FallClumpAmount(float progress, float shell)
{
    return FallClumpHeight * smoothstep(0.05, 0.9, progress) * (1 - saturate((progress - 1) * 3)) *
        lerp(1, FallShellClump, shell);
}

// 1 on the sheet, 0 at the end of a sheet with End Pin: a smooth ramp over End Pin times the scale from the end
// (mesh meters, UV4.z). 1 everywhere without End Pin.
float FallEndFree(float endDistance, float scale)
{
    return _FallEndPin > 0 ? smoothstep(0, 1, saturate(endDistance / (_FallEndPin * scale))) : 1;
}

// 0 on the drop, 1 at the plunge, 0 again some way out over the pool.
float FallBoil(float progress)
{
    return smoothstep(0.97, 1.03, progress) * (1 - smoothstep(1.06, 1.5, progress));
}

// A texture coordinate along the flow that moves with the water: the travel time of the water minus the time,
// in tiles. The texture repeats every tile, so only the phase of the time counts. A speed scale above 1 moves the
// texture faster than the water.
float FallAlong(float travel, float tile, float speed)
{
    return travel / tile - WaterClockPhase(speed / tile);
}

// The streak textures sit on a grid of triangles (hex tiling, as HexFoamDetail): each grid point shows the texture
// with its own random shift, mirrored across the flow or not, and the three points around a pixel blend with
// sharpened weights. The streaks stay along the flow, and the texture shows no repeat in rows or lanes. Rows of the
// grid are SheetRowHeight tiles apart along the flow. The streak position along the flow wraps every
// SheetPeriodRows rows, so the random values of the grid repeat with the same period and the texture moves without
// a jump.
static const float SheetRowHeight = 0.75;
static const float SheetPeriodRows = 64;
static const float SheetHexSharpness = 3.0;
// Cells along the flow after which the noise fields of the curtain repeat. The field positions along the flow wrap
// with this period, so the fields move without a jump.
static const float FallFieldPeriod = 64;

// A position along the flow that moves with the water: the travel time in cells of a length (seconds of travel
// time) minus the time. It wraps every period cells, so a texture or noise that repeats with that period moves
// without a jump.
float FallAlongPeriodic(float travel, float length, float period)
{
    return travel / length - period * WaterClockPhase(1 / (length * period));
}

// A streak texture position on the sheet: across the flow in streak widths, along it in travel time with rate tiles
// per second of travel time. The texture moves exactly with the water and stretches where the water speeds up. A
// speed scale moves a layer faster or slower than the water. The time term is the same over the whole sheet, so the
// texture does not drift, shear or pulse. Textures that flowed in phases from a fixed start pattern changed in
// place and did not move down with the water. uv is the continuous position for the texture gradients, uv0 to uv2
// the shifted positions of the three grid points, mirror their sign across the flow.
struct SheetUV
{
    float2 uv;
    float2 uv0;
    float2 uv1;
    float2 uv2;
    float3 mirror;
    float3 weights;
};

void SheetHexPoint(float2 gridPoint, float layer, float2 uv, out float2 shifted, out float mirror)
{
    // Points with the same position across the flow have the same 2 x column + row.
    float row = gridPoint.y - SheetPeriodRows * floor(gridPoint.y / SheetPeriodRows);
    float2 key = float2(2 * gridPoint.x + gridPoint.y, row + layer * SheetPeriodRows);
    float2 random = LoogaFoamHash(key);
    mirror = LoogaFoamHash(key + float2(0, 4 * SheetPeriodRows)).x < 0.5 ? -1 : 1;
    shifted = float2(uv.x * mirror, uv.y) + random;
}

SheetUV SheetFlow(float across, float travel, float rate, float speedScale, float widthScale, float lengthScale,
    float layer)
{
    float tile = lengthScale / max(rate, 0.01);
    float u = across / max(FallStreakWidth * widthScale, 0.01) + layer * 0.37;
    float period = SheetPeriodRows * SheetRowHeight;
    float v = travel / tile - period * WaterClockPhase(speedScale / (tile * period));
    SheetUV result;
    result.uv = float2(u, v);
    float row = v / SheetRowHeight;
    float2 skewed = float2(u - 0.5 * row, row);
    float2 base = floor(skewed);
    float3 local = float3(skewed - base, 0);
    local.z = 1 - local.x - local.y;
    float upper = step(0, -local.z);
    float flip = 2 * upper - 1;
    float3 weights = float3(-local.z * flip, upper - local.y * flip, upper - local.x * flip);
    weights = pow(max(weights, 0), SheetHexSharpness);
    result.weights = weights / (weights.x + weights.y + weights.z);
    SheetHexPoint(base + upper, layer, result.uv, result.uv0, result.mirror.x);
    SheetHexPoint(base + float2(upper, 1 - upper), layer, result.uv, result.uv1, result.mirror.y);
    SheetHexPoint(base + float2(1 - upper, upper), layer, result.uv, result.uv2, result.mirror.z);
    return result;
}

// Blend of the three grid samples that keeps the contrast of one sample: a plain blend of different samples is
// flatter, so the cell edges showed as soft patches.
float SheetBlend(float3 values, float3 weights, float mean)
{
    return mean + dot(weights, values - mean) * rsqrt(dot(weights, weights));
}

// The texture gradients come from the continuous position: the shifts step at the cell edges and would select a
// blurred mip there.
#define SHEET_SAMPLE(tex, sheetUV) SheetBlend(float3( \
    SAMPLE_TEXTURE2D_GRAD(tex, sampler_FallNoiseMap, sheetUV.uv0, ddx(sheetUV.uv) * float2(sheetUV.mirror.x, 1), \
        ddy(sheetUV.uv) * float2(sheetUV.mirror.x, 1)).r, \
    SAMPLE_TEXTURE2D_GRAD(tex, sampler_FallNoiseMap, sheetUV.uv1, ddx(sheetUV.uv) * float2(sheetUV.mirror.y, 1), \
        ddy(sheetUV.uv) * float2(sheetUV.mirror.y, 1)).r, \
    SAMPLE_TEXTURE2D_GRAD(tex, sampler_FallNoiseMap, sheetUV.uv2, ddx(sheetUV.uv) * float2(sheetUV.mirror.z, 1), \
        ddy(sheetUV.uv) * float2(sheetUV.mirror.z, 1)).r), sheetUV.weights, 0.5)

#define SHEET_SAMPLE_LOD(tex, sheetUV) SheetBlend(float3( \
    SAMPLE_TEXTURE2D_LOD(tex, sampler_FallNoiseMap, sheetUV.uv0, 0).r, \
    SAMPLE_TEXTURE2D_LOD(tex, sampler_FallNoiseMap, sheetUV.uv1, 0).r, \
    SAMPLE_TEXTURE2D_LOD(tex, sampler_FallNoiseMap, sheetUV.uv2, 0).r), sheetUV.weights, 0.5)

// One grid sample of the streak normal. A mirrored sample has its slope across the flow mirrored too.
half2 SheetNormalSample(float2 uv, float mirror, float2 dx, float2 dy, float strength)
{
    float2 scale = float2(mirror, 1);
    half3 normal = UnpackNormalScale(SAMPLE_TEXTURE2D_GRAD(_FallNormalMap, sampler_FallNoiseMap, uv, dx * scale,
        dy * scale), strength);
    return normal.xy * half2(mirror, 1);
}

half3 SheetNormal(SheetUV sheetUV, float strength)
{
    float2 dx = ddx(sheetUV.uv);
    float2 dy = ddy(sheetUV.uv);
    half2 a = SheetNormalSample(sheetUV.uv0, sheetUV.mirror.x, dx, dy, strength);
    half2 b = SheetNormalSample(sheetUV.uv1, sheetUV.mirror.y, dx, dy, strength);
    half2 c = SheetNormalSample(sheetUV.uv2, sheetUV.mirror.z, dx, dy, strength);
    float3 w = sheetUV.weights;
    return half3(SheetBlend(float3(a.x, b.x, c.x), w, 0), SheetBlend(float3(a.y, b.y, c.y), w, 0), 1);
}

// Smooth value noise along a line, 0 to 1, with a cell of 1. It does not repeat.
float FallLineNoise(float x, float seed)
{
    float cell = floor(x);
    float f = x - cell;
    f = f * f * (3 - 2 * f);
    return lerp(LoogaFoamHash(float2(cell, seed)).x, LoogaFoamHash(float2(cell + 1, seed)).x, f);
}

// Smooth value noise, 0 to 1, with a cell of 1, that repeats every FallFieldPeriod cells along y and not across.
float FallFieldNoise(float2 position, float seed)
{
    float2 cell = floor(position);
    float2 f = position - cell;
    f = f * f * (3 - 2 * f);
    float y0 = cell.y - FallFieldPeriod * floor(cell.y / FallFieldPeriod);
    float y1 = y0 + 1 < FallFieldPeriod ? y0 + 1 : 0;
    y0 += seed * FallFieldPeriod;
    y1 += seed * FallFieldPeriod;
    float a = LoogaFoamHash(float2(cell.x, y0)).x;
    float b = LoogaFoamHash(float2(cell.x + 1, y0)).x;
    float c = LoogaFoamHash(float2(cell.x, y1)).x;
    float d = LoogaFoamHash(float2(cell.x + 1, y1)).x;
    return lerp(lerp(a, b, f.x), lerp(c, d, f.x), f.y);
}

// Two octaves of FallFieldNoise, 0 to 1: one octave of value noise shows the square grid of its cells. The second
// octave has twice the cells along y, so it repeats with the same period.
float FallFieldNoise2(float2 position, float seed)
{
    float noise = 0.65 * FallFieldNoise(position, seed) +
        0.35 * FallFieldNoise(position * float2(2.3, 2) + float2(0.5, 0.5), seed + 4);
    return saturate((noise - 0.5) * 1.35 + 0.5);
}

// Thickness of the water along the lip, from 0 (a thin, glassy veil) to 1 (a thick jet), at a distance along the
// lip in sheet units. A real lip is not even: the water gathers in jets where the lip is low and runs thin between
// them. Three octaves give jets and gaps of many widths. The field is fixed in place, as the lip is.
float FallJet(float lipArc)
{
    float x = lipArc / max(FallJetSize, 0.1);
    float noise = 0.55 * FallLineNoise(x, 3) + 0.3 * FallLineNoise(x * 2.7 + 0.31, 5) +
        0.15 * FallLineNoise(x * 7.3 + 0.67, 7);
    return smoothstep(0.28, 0.72, noise);
}

// Side movement of the strands from -1 to 1. It moves with the water, so the strand edges fray and wander as
// they fall.
float FallFray(float lipArc, float travel)
{
    return FallFieldNoise2(float2(lipArc / 7.0, FallAlongPeriodic(travel, 0.45, FallFieldPeriod)), 1) * 2 - 1;
}

// Falling clusters of water, from 0 to 1: a dense head with a tail above it. They move exactly with the water, so
// they stretch as the water speeds up.
float FallComet(float lipArc, float travel)
{
    float2 position = float2(lipArc / max(FallCometSize, 0.1),
        FallAlongPeriodic(travel, max(FallCometLength, 0.01), FallFieldPeriod));
    // The head is the lowest part (largest travel time): a point sees the clusters below it as its tail.
    float head = FallFieldNoise2(position, 2);
    float tail = max(FallFieldNoise2(position + float2(0, 0.35), 2) * 0.8,
        FallFieldNoise2(position + float2(0, 0.7), 2) * 0.6);
    return smoothstep(0.5, 0.85, max(head, tail));
}

// Share of the curtain relief along the drop, 0 to 1.4: none before the bend over the brink, so the sheet start
// stays on the weld line, then growing as the curtain spreads, and gone before the bend into the water below.
float FallReliefShape(float progress)
{
    return smoothstep(0.02, 0.3, progress) * (1 - smoothstep(0.85, 1, progress)) * lerp(0.6, 1.4, saturate(progress));
}

// The foam shells move this many times more over the falling clusters than the sheet.
static const float ShellClusterScale = 3.0;

// Height of the falling clusters over the curtain, in meters.
float FallClusterHeight()
{
    return 0.5 * _FallJetBulge * _FallCometStrength;
}

// Share of the falling clusters along the drop: they form where the curtain breaks up.
float FallClusterShare(float progress)
{
    return smoothstep(FallBreakup * 0.5, FallBreakup * 1.5, progress);
}

// Pool foam in flow coordinates: across the flow (meters, wider toward the pool end, so the foam spreads out)
// and along the flow in travel time, so it moves exactly with the water. Like the foam below real falls, it
// is stretched along the flow into streaks and lace, and a slowly changing large noise bends the streaks like
// eddies. Returns the streak pattern (0 to 1), the fine lace (0 to 1) and a broad patch noise (0 to 1).
float3 FallPoolFoam(float across, float travel, float2 position, float pool, float time)
{
    float2 warpUv = position / 47.0 + time * float2(0.004, -0.006);
    float2 warp = float2(FallBroadNoise(warpUv, 6), FallBroadNoise(Rotate(warpUv, 1.3) + 0.37, 6)) * 2 - 1;
    float speedTile = max(FallPoolTileSpeed, 0.1);
    float x = across / (1 + FallPoolSpread * pool) + warp.x * _FallPoolWarp;
    float t = travel + warp.y * _FallPoolWarp / speedTile;
    float width = max(FallPoolStreakWidth, 0.1);
    float streakLength = max(FallPoolStreakLength, 0.1) / speedTile;
    // Smooth lanes along the flow decide where the foam gathers. The foam itself is a lace of bubble cells
    // at two scales, mildly stretched along the flow.
    float streaks = FallBroadNoise(float2(x / (width * 3) + 0.17, FallAlong(t, streakLength, 1)), 6);
    // The lace takes only a slight wobble from the eddy noise: a shift of a whole tile or more smears any
    // texture into marble swirls. Its cells are about round at 7 m/s and bunch up where the water slows.
    float xLace = across / (1 + FallPoolSpread * pool) + warp.x * width * 0.25;
    float tLace = travel + warp.y * 0.05;
    // A mip bias blurs the cell walls, so the foam looks soft, not like a sharp net.
    float lace = 0.6 * SAMPLE_TEXTURE2D_BIAS(_FallPoolFoamMap, sampler_FallNoiseMap,
            float2(xLace / (width * 3.2) + 0.71, FallAlong(tLace, width * 3.2 / 7.0, 1) + 0.53), 1.5).r +
        0.4 * SAMPLE_TEXTURE2D_BIAS(_FallPoolFoamMap, sampler_FallNoiseMap,
            float2(xLace / (width * 1.3) + 0.29, FallAlong(tLace, width * 1.3 / 7.0, 1) + 0.11), 1.5).r;
    float patches = FallBroadNoise(float2(x / 37.0 + 0.61, FallAlong(t, 37.0 / speedTile, 1)), 7);
    return float3(streaks, lace, patches);
}

// Meters per sheet unit: the scale of the fall object.
float FallFrameScale()
{
    return length(GetObjectToWorldMatrix()._m00_m10_m20);
}

Varyings FallVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    // Bulges grow with the air on the drop. The plunge boils. Before the brink nothing moves the surface, so the
    // sheet start lies on the weld line of the body.
    float progress = input.sheet.z;
    SheetUV streak = SheetFlow(input.sheet.x, input.fallFlow.w, input.fallFlow.x, 1, 1, 1, 0);
    float height = SHEET_SAMPLE_LOD(_FallHeightMap, streak);
    float amount = FallBulgeHeight * smoothstep(0, 0.8, saturate(progress)) * (1 - saturate(progress - 1) * 2);
    amount *= lerp(1, FallShellBulge, input.extra.w);
    // Relief of the curtain: thick jets stand out and thin parts lie back, and the falling clusters are lumps on it.
    float lipArc = input.sheet.x - input.regime.z;
    float jetOffset = 0;
    [branch] if (_FallJetVariation > 0)
    {
        // The foam shells billow out over the clusters more than the sheet, so the white water lies in layers.
        float cluster = FallComet(lipArc, input.fallFlow.w) * FallClusterShare(progress) * FallClusterHeight() *
            lerp(1, ShellClusterScale, input.extra.w);
        jetOffset = ((FallJet(lipArc) - 0.5) * 2 * _FallJetBulge + cluster) * _FallJetVariation *
            FallReliefShape(progress);
    }
    // The plunge boils with the broad clump field only: the pool mesh is coarse, and the fine streak
    // texture made the pool surface ripple in sharp, jumping points.
    float broad = FallBroadClump(input.sheet.x, input.fallFlow.w);
    // 1 on the sheet, 0 at its end: the end of a sheet that falls into water stays still and sinks.
    float free = FallEndFree(input.extra.z, 1);
    float3 positionOS = input.positionOS.xyz + input.normalOS * free * (jetOffset + (height - 0.4) * amount +
        (broad - 0.35) * FallClumpAmount(progress, input.extra.w) + (broad - 0.4) * FallBoilHeight *
        FallBoil(progress));
    float3 positionWS = TransformObjectToWorld(positionOS);
    positionWS.y += (LoogaBoils(positionWS.xz, _Time.y).x * _FallSeaBoil - FallEndSink) * (1 - free);
    VertexNormalInputs normal = GetVertexNormalInputs(input.normalOS, input.tangentOS);
    // Toward the plunge and over the pool the depth moves toward the camera. A move along the view ray keeps
    // the screen position, so only the depth test changes.
    float bias = _FallPoolDepthBias * smoothstep(0.95, 1.0, progress);
    float3 towardCamera = normalize(GetCameraPositionWS() - positionWS);
    output.positionCS = TransformWorldToHClip(positionWS + towardCamera * bias);
    output.positionWS = positionWS;
    output.normalWS = normal.normalWS;
    output.tangentWS = float4(normal.tangentWS, input.tangentOS.w * GetOddNegativeScale());
    output.sheet = input.sheet;
    output.extra = input.extra;
    output.fallFlow = input.fallFlow;

    // The body look near the brink takes the same flow and regime as the body at the weld. The near ocean grid
    // reads its flow from the shore map and has no regime values, so the sheet does the same on the ocean.
    float2 flow = input.flow.xy;
    float2 regime = input.regime.xy;
    #if defined(_OCEAN_WAVES)
    [branch] if (_LoogaOceanParams.x > 0)
    {
        float2 shoreUV = (positionWS.xz - _ShoreMapRect.xy) * _ShoreMapRect.zw;
        bool covered = _ShoreMapRect.z > 0 && all(shoreUV > 0) && all(shoreUV < 1);
        flow = covered ? SAMPLE_TEXTURE2D_LOD(_ShoreMap, sampler_ShoreMap, shoreUV, 0).ba : 0;
        regime = 0;
    }
    #endif
    output.surface = float4(positionWS.xz, lipArc, ComputeFogFactor(TransformWorldToHClip(positionWS).z));
    output.flow = float4(flow, input.flow.z, positionWS.y);
    output.regime = regime;
    return output;
}

// The fall look at a pixel, before the light.
struct FallSurface
{
    float2 screenUV;
    float sceneEye;
    float surfaceEye;
    half3 view;
    half3 detail;
    half3 normal;
    float height;
    float mask;
    float clump;
    float clumpAmount;
    float onset;
    float onPool;
    half foam;
    float aeration;
    float plume;
    float runOut;
    // Share of the clear fall water over the body look: 0 before the brink, 1 past the clear handoff.
    float clearShow;
    half alpha;
    // Thickness of the water along the lip (1 without Jet Variation), the falling clusters (0 to 1) and the share of
    // the open spray veil (0 to 1).
    float jet;
    float comet;
    float gap;
};

FallSurface EvaluateFall(Varyings input)
{
    FallSurface fall = (FallSurface)0;
    float progress = input.sheet.z;
    float pool = saturate(progress - 1);
    float onPool = saturate(pool * 40);
    float rate = input.fallFlow.x;
    float speed = input.fallFlow.y;
    float brink = input.fallFlow.z;
    float travel = input.fallFlow.w;
    // Opaque surfaces in front hide the sheet. Transparent water does not, so the pool foam lies on it.
    fall.screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
    fall.sceneEye = LinearEyeDepth(WaterSceneDepth(fall.screenUV), _ZBufferParams);
    fall.surfaceEye = LinearEyeDepth(input.positionWS, GetWorldToViewMatrix());
    clip(fall.sceneEye - fall.surfaceEye + 0.02);
    // Three streak layers: fine streaks, a narrower faster layer and a wide slower layer.
    SheetUV a = SheetFlow(input.sheet.x, travel, rate, 1, 1, 1, 0);
    SheetUV b = SheetFlow(input.sheet.x, travel, rate, 1.37, 0.61, 1.6, 1);
    SheetUV c = SheetFlow(input.sheet.x, travel, rate, 0.73, 2.3, 2.4, 2);

    half3 nA = SheetNormal(a, _FallNormalStrength);
    half3 nB = SheetNormal(b, _FallNormalStrength * 0.7);
    half3 nC = SheetNormal(c, _FallNormalStrength * 0.8);

    // Variation along the lip (Jet Variation): thick jets with thin, glassy water between them. Past Breakup the
    // curtain breaks into strands: their edges fray as they fall, gaps open between them where only spray falls,
    // and clusters of water fall down the strands and across the gaps.
    float variation = _FallJetVariation;
    float jet = 1;
    float comet = 0;
    float gap = 0;
    float breakup = 0;
    float2 reliefSlope = 0;
    [branch] if (variation > 0)
    {
        float lipArc = input.surface.z;
        breakup = FallClusterShare(progress) * (1 - onPool);
        jet = FallJet(lipArc);
        float cluster = FallComet(lipArc, travel);
        comet = cluster * breakup * _FallCometStrength;
        // The slopes of the relief (the vertex offset in FallVertex) turn the normal, so the jets read as round
        // columns and the clusters as lumps.
        float stepAcross = max(FallCometSize * 0.25, 0.25);
        float stepTravel = max(FallCometLength * 0.25, 0.01);
        float clusterHeight = FallClusterHeight() * breakup * lerp(1, ShellClusterScale, input.extra.w);
        reliefSlope = float2(
            (FallJet(lipArc + 1) - FallJet(lipArc - 1)) * _FallJetBulge +
                (FallComet(lipArc + stepAcross, travel) - cluster) / stepAcross * clusterHeight,
            (FallComet(lipArc, travel + stepTravel) - cluster) / (stepTravel * max(speed, 1)) * clusterHeight) *
            FallReliefShape(progress) * variation * FallClumpNormal;
        // Below the break-up the curtain is a veil of spray with denser strands and falling clusters in it. Where
        // both are thin, the veil opens and the scene behind shows.
        float frayed = FallJet(lipArc + FallFray(lipArc, travel) * _FallStrandFray * breakup);
        float density = frayed * 0.8 + comet * 0.9;
        float openShare = _FallGapShare * smoothstep(FallBreakup, 0.85, progress) * (1 - onPool);
        gap = smoothstep(-0.3, 0.3, openShare - density) * saturate(openShare * 10) * variation;
    }
    // Glassy over the brink: the detail and the air grow over the onset.
    float onset = smoothstep(_FallAirStart, _FallAirStart + max(_FallAirOnset, 0.01), brink);
    // The clump slopes, across the flow and along it (meters of travel at the local speed), turn the normal.
    float clumpAmount = FallClumpAmount(progress, input.extra.w);
    float clump = FallClump(input.sheet.x, travel);
    float stepAcross = FallClumpSize * 0.15;
    float stepTravel = FallClumpPeriod * 0.15;
    float2 clumpSlope = float2(
        (FallClump(input.sheet.x + stepAcross, travel) - FallClump(input.sheet.x - stepAcross, travel)) /
            (2 * stepAcross),
        (FallClump(input.sheet.x, travel + stepTravel) - FallClump(input.sheet.x, travel - stepTravel)) /
            (2 * stepTravel * max(speed, 1))) * clumpAmount * FallClumpNormal;
    // White water gets weaker streak normals: foam is soft, not glassy. The air of the drop sets the share.
    float softFoam = lerp(1, FallFoamNormal, saturate(progress / max(FallFullAirProgress, 0.05)) * onset);
    half3 detail = normalize(half3((nA.xy + nB.xy + nC.xy) * lerp(1, 0.35, onPool) * lerp(0.3, 1, onset) *
        softFoam - clumpSlope - reliefSlope, 1));
    float3 bitangent = cross(input.normalWS, input.tangentWS.xyz) * input.tangentWS.w;
    half3x3 frame = half3x3(input.tangentWS.xyz, bitangent, input.normalWS);
    half3 normal = normalize(TransformTangentToWorld(detail, frame));

    float height = 0.5 * SHEET_SAMPLE(_FallHeightMap, a) + 0.5 * SHEET_SAMPLE(_FallHeightMap, c);
    float mask = 0.6 * SHEET_SAMPLE(_FallFoamMask, b) + 0.4 * SHEET_SAMPLE(_FallFoamMask, c);

    // Air starts at the brink, grows along the drop and along the walls.
    float wall = saturate(1 - input.extra.x / max(FallWallFoamWidth, 0.01)) * FallWallFoam;
    float air = min(lerp(FallStartAir, 1, saturate(progress / FallFullAirProgress)) + wall, _FallMaxAir) * onset;
    // Below the bend over the brink, thick jets carry more air than the thin water between them, until the curtain
    // breaks up. Over the bend the white water stays even: thin foam there showed the bend as deep blue water.
    air *= lerp(1, lerp(0.7, 1.1, jet), variation * (1 - breakup) * smoothstep(10, 25, brink));
    air = max(air, FallBoil(progress) * 0.95);
    float pattern = mask * 0.75 + height * 0.35;
    half foam = smoothstep(1 - air, 1 - air + FallAirSoftness, pattern + air * 0.25);

    float aeration = 0;
    // Share of the clear pool water that the sheet shows: all of it in the basin, none of it out on the sea.
    float plume = 1;
    // Pool: a solid white boil at each plunge with a ragged edge, then foam that breaks into streaks and
    // lace along the flow and thins out with the distance, with clear water between the streaks.
    [branch] if (onPool > 0)
    {
        float3 poolFoam = FallPoolFoam(input.sheet.x, travel, input.positionWS.xz, pool, _Time.y);
        float poolDistance = pool * _FallPoolLength;
        float boilEdge = FallPoolBoilLength * (0.6 + 0.8 * poolFoam.x);
        half boil = 1 - smoothstep(boilEdge * 0.7, boilEdge, poolDistance);
        // Past the training walls the milky water mixes into the sea. A slow, smooth noise moves the fade
        // edges, so the plume and the sheet sides have no straight outline. The plume starts to thin a little
        // inside the walls. The sides fade over half the open fade distance.
        float openFade = max(FallPoolOpenFade, 0.1);
        float2 raggedUv = input.positionWS.xz + _Time.y * float2(0.15, -0.1);
        float ragged = 0.65 * SAMPLE_TEXTURE2D_LOD(_FallNoiseMap, sampler_FallNoiseMap, raggedUv / 61.0, 7).r +
            0.35 * SAMPLE_TEXTURE2D_LOD(_FallNoiseMap, sampler_FallNoiseMap, raggedUv / 23.0 + 0.43, 7).r;
        ragged = saturate((ragged - 0.1) / 0.3) - 0.5;
        plume = 1 - smoothstep(-0.2 * openFade, openFade,
            poolDistance - _FallPoolOpenStart + ragged * openFade * 0.6);
        float sides = smoothstep(0, openFade * 0.5, input.extra.z + ragged * openFade * 0.3);
        plume *= sides;
        // Bubbles under the surface make the water milky near the plunge and in the whole basin.
        aeration = max(boil, exp(-poolDistance / max(_FallPoolAeration, 0.1)) * (0.7 + 0.5 * poolFoam.y));
        float milkyReach = max(FallPoolMilkyReach, 0.1);
        float milky = 1 - smoothstep(0.3 * milkyReach, milkyReach, poolDistance + ragged * milkyReach * 0.4);
        aeration = saturate(max(aeration, FallPoolBasinAeration * plume * milky * (0.8 + 0.4 * poolFoam.z))) *
            onPool;
        // The foam amount falls with the distance, patchy across the pool, and fades at the sheet sides.
        float density = exp(-max(poolDistance - FallPoolBoilLength, 0) / max(_FallPoolFoamReach, 0.1)) *
            lerp(1 - 0.6 * _FallPoolRaftCover, 1, poolFoam.z) * sides;
        density = saturate(density + wall * 0.4);
        // Erosion: a rising threshold eats the streaks from their thin parts, so the foam breaks into
        // lace and trails instead of fading as a whole. The wide edge and the thin, partly clear foam make
        // the foam soft.
        float poolPattern = poolFoam.y * 0.8 + poolFoam.x * 0.6 - 0.1;
        float threshold = 0.95 - density * 0.8;
        half streakFoam = smoothstep(threshold - 0.15, threshold + _FallPoolFoamSoftness * 0.7, poolPattern);
        half poolWhite = max(boil, streakFoam * saturate(density * 2.5) * lerp(0.7, 1, saturate(density * 1.5)));
        foam = lerp(foam, poolWhite, onPool);
        // Flat foam shading: deep cavities make the pool foam look coarse.
        height = lerp(height, 0.55 + 0.45 * saturate(poolPattern), onPool);
        mask = lerp(mask, poolPattern, onPool);

        // Pool ripples in the same coordinates as the foam, so they move with the water. The streak
        // ripples of the drop use time-cycled phases that slide several tiles per cycle at this speed and
        // only shimmer in place.
        float tile = FallPoolFoamSize / max(FallPoolTileSpeed, 0.1);
        float across = input.sheet.x / (1 + FallPoolSpread * pool);
        half3 r0 = UnpackNormalScale(SAMPLE_TEXTURE2D(_FallNormalMap, sampler_FallNoiseMap,
            float2(across / (FallPoolFoamSize * 0.5), FallAlong(travel, tile * 0.5, 1))), _FallNormalStrength);
        half3 r1 = UnpackNormalScale(SAMPLE_TEXTURE2D(_FallNormalMap, sampler_FallNoiseMap,
            float2(across / (FallPoolFoamSize * 1.3) + 0.41, FallAlong(travel, tile * 1.3, 1) + 0.27)),
            _FallNormalStrength);
        // Churned, milky water has weaker ripples, so it does not look glassy.
        half3 poolDetail = normalize(half3((r0.xy + r1.xy) * 0.4 * (1 - 0.6 * aeration), 1));
        detail = normalize(lerp(detail, poolDetail, onPool));
        normal = normalize(TransformTangentToWorld(detail, frame));
    }

    half3 view = GetWorldSpaceNormalizeViewDir(input.positionWS);
    half fresnel = 0.02 + 0.98 * pow(1 - saturate(dot(normal, view)), 5);
    // The drop is opaque: its clear water shows the refracted scene. Over the pool the clear water lets
    // the pool surface show. The sheet fades in at its start and out at its end and sides.
    // On the drop the clear water fades in over the handoff, where the body look under it fades out.
    float clearShow = lerp(smoothstep(_FallClearHandoff.x, _FallClearHandoff.y, brink), 1, onPool);
    half poolClear = lerp(lerp(0.75, fresnel * 0.5, smoothstep(0.05, 0.4, pool)), 0.95, aeration);
    poolClear = max(poolClear, FallPoolBasinCover) * plume;
    half alpha = lerp(lerp(1, poolClear, onPool) * clearShow, 1, foam);
    // The shell starts at the crest, keeps only the large lumps, covers more lower down and fades at the
    // bay walls.
    float coverage = FallShellCoverage * lerp(0.7, 1.1, saturate(progress));
    float lumps = smoothstep(1 - coverage, 1 - coverage + FallShellSoftness, pattern * 0.7 + height * 0.5);
    float shellAlpha = foam * lumps * saturate(input.extra.x / 1.2) * smoothstep(0, 0.06, progress);
    // A sheet that runs out onto water: the foam shell fades out before its end, so its loose lower edge does
    // not hang over the water like a curtain. The part past the plunge is white water that runs out onto the
    // water and fades at its end (End Fade), so the sheet and the water meet as one surface.
    float runOut = 0;
    [branch] if (_FallEndPin > 0)
    {
        shellAlpha *= FallEndFree(input.extra.z, ShellEndFade);
        // The white water comes in over the bend, so a clear jet has no line where it turns white.
        runOut = smoothstep(0.9, 1.1, progress);
        alpha = lerp(alpha, 1, runOut);
    }
    // In a gap the curtain has broken up: only a thin spray falls there, streaked along the flow, and the scene
    // behind shows through.
    half spray = _FallGapSpray * saturate(0.5 + mask);
    alpha = lerp(alpha, spray, gap);
    shellAlpha *= 1 - gap;
    foam = lerp(foam, 1, gap);
    // With End Sink, the part past the plunge lies in the water and does not draw.
    alpha *= FallEndSink > 0 ? 1 - onPool : 1;
    alpha = lerp(alpha, shellAlpha, input.extra.w);
    alpha *= saturate(input.sheet.w / max(FallStartFade, 0.01));
    alpha *= saturate(input.extra.z / max(_FallEndFade, 0.01));

    fall.view = view;
    fall.detail = detail;
    fall.normal = normal;
    fall.height = height;
    fall.mask = mask;
    fall.clump = clump;
    fall.clumpAmount = clumpAmount;
    fall.onset = onset;
    fall.onPool = onPool;
    fall.foam = foam;
    fall.aeration = aeration;
    fall.plume = plume;
    fall.runOut = runOut;
    fall.clearShow = clearShow;
    fall.alpha = alpha;
    fall.jet = lerp(1, jet, variation);
    fall.comet = comet * variation;
    fall.gap = gap;
    return fall;
}

// Color of the fall look without fog: the clear water with the water light, milky water and the white water.
half3 ShadeFall(Varyings input, FallSurface fall)
{
    Light light = GetMainLight(TransformWorldToShadowCoord(input.positionWS));
    #if defined(_LOOGA_TRANSPARENT_SHADOW_PAGES) || defined(_LOOGA_TRANSPARENT_SHADOW_RAYS)
    light.shadowAttenuation = LoogaSurfaceMainLightShadow(input.positionWS, fall.screenUV);
    #endif
    half3 sun = light.color * (light.shadowAttenuation * light.distanceAttenuation);
    half3 normal = fall.normal;
    half3 view = fall.view;
    half3 ambient = SampleSH(normal);
    float nl = dot(normal, light.direction);

    // White water: wrapped diffuse, darker troughs, broad rough highlight and light through it from behind.
    half cavity = lerp(1 - _FallFoamShadow, 1, saturate(fall.height * 1.4 * lerp(1, fall.mask + 0.3, 0.5)));
    half wrap = saturate((nl + FallFoamWrap) / (1 + FallFoamWrap));
    // The hollows between the clumps are darker, so the clumps read as round, separate forms.
    float clumpWeight = saturate(fall.clumpAmount / max(FallClumpHeight, 0.01));
    cavity *= lerp(1, lerp(1 - FallClumpShadow, 1, smoothstep(0.05, 0.8, fall.clump)), clumpWeight);
    // Thin water and the open spray veil scatter less light than the dense strands and the falling clusters.
    cavity *= lerp(0.7, 1.05, fall.jet) * (1 + 0.4 * fall.comet) * (1 - 0.3 * fall.gap);
    half3 foamLit = FallFoamColor.rgb * (ambient * (0.65 + 0.35 * fall.height) + sun * wrap) * cavity;
    // Light through the thin water at the silhouette.
    half rim = pow(1 - saturate(dot(normal, view)), 3) * FallFoamRim;
    foamLit += FallFoamColor.rgb * (ambient + sun * 0.5) * rim;
    half back = pow(saturate(dot(view, -normalize(light.direction + normal * 0.4))), 3);
    foamLit += _FallTranslucencyColor.rgb * sun * back * FallTranslucency * (0.5 + 0.5 * (1 - fall.height));
    half3 halfDir = SafeNormalize(light.direction + view);
    float nh = saturate(dot(normal, halfDir));
    foamLit += sun * pow(nh, 24) * 0.08 * saturate(nl);

    // Clear water: the same water light as the body, with the path through the falling water. The bubbles in
    // milky water scatter the light, so it shows no clear, bent image of the scene behind and is rough.
    WaterLightInput lightInput;
    lightInput.positionWS = input.positionWS;
    lightInput.screenUV = fall.screenUV;
    lightInput.view = view;
    lightInput.normal = normal;
    lightInput.reflectionNormal = normal;
    lightInput.screenReflectionNormal = normal;
    lightInput.fresnelNormal = normal;
    lightInput.screenReflection = 0;
    lightInput.refractedUV = fall.screenUV + fall.detail.xy * FallRefraction * (1 - fall.aeration);
    // At the brink the sheet shows the same shallow water over the crest as the water beside it.
    // Past the brink, thin glassy water is a layer with air behind it, so the light path through it is short.
    float maxPath = lerp(30, 4, smoothstep(10, 25, input.fallFlow.z) * (1 - fall.jet));
    float thickness = clamp(fall.sceneEye - fall.surfaceEye, max(input.extra.y, FallMinPath * fall.onset), maxPath);
    // The churned basin water is deep and cloudy.
    lightInput.path = max(thickness, FallPoolMinPath * fall.plume * fall.onPool);
    lightInput.cloud = 0;
    lightInput.crestLight = 0;
    lightInput.subFoam = 0;
    lightInput.perceptualRoughness = lerp(1 - _Smoothness, 0.55, fall.aeration);
    lightInput.foamArea = 0;
    lightInput.foam = fall.foam;
    lightInput.gloss = 1 - fall.aeration * 0.85;
    lightInput.planar = 0;
    half3 clear = WaterLight(lightInput, light, sun);
    // Aerated water scatters the light back like thin foam: pale, milky and soft.
    half3 aerated = _FallAeratedColor.rgb * (ambient * 0.9 + sun * (0.35 + 0.25 * saturate(nl))) *
        lerp(0.85, 1.05, fall.mask);
    clear = lerp(clear, aerated, fall.aeration);

    half3 color = lerp(clear, foamLit, fall.foam);
    color = lerp(color, foamLit, fall.runOut);
    // The shell adds only white water. Its clear water refracted the scene, so the thin edges and folds of the
    // shell lumps showed as glassy slivers.
    return lerp(color, foamLit, input.extra.w);
}

// One surface from the weld to the plunge: the body look of the water that feeds the fall, and over it the fall
// look, which comes in past the brink. At the weld line the sheet draws exactly the body.
half4 FallFragment(Varyings input)
{
    FallSurface fall = EvaluateFall(input);
    #if defined(_WATER_FALL_DEPTH)
    // Depth of the solid parts of the sheet, before its color pass: the white water of the drop and the body look
    // before the brink, which writes depth like the body itself, so effects behind it stay hidden on both sides of
    // the weld line.
    clip(_FallDepthEnd - input.sheet.z);
    half bodyAlpha = input.extra.w < 0.5
        ? saturate((fall.sceneEye - fall.surfaceEye) / max(_EdgeFade, 1e-3)) * saturate(input.flow.z) *
            (1 - fall.clearShow)
        : 0;
    clip(fall.alpha + bodyAlpha * (1 - fall.alpha) - 0.5);
    return 0;
    #else
    half bodyAlpha = 0;
    half3 bodyColor = 0;
    [branch] if (fall.clearShow < 0.999 && input.extra.w < 0.5)
    {
        BodyInput body;
        body.positionWS = input.positionWS;
        body.positionCS = input.positionCS;
        body.grid = input.surface.xy;
        body.flow = input.flow.xy;
        body.flowAlpha = input.flow.z;
        body.surfaceHeight = input.flow.w;
        body.regime = input.regime;
        body.vertexShoreHeight = 0;
        body.lipDistance = -input.fallFlow.z * FallFrameScale();
        body.up = normalize(input.normalWS);
        bool cut;
        bodyColor = ShadeBody(body, bodyAlpha, cut);
        bodyAlpha = cut ? 0 : bodyAlpha * (1 - fall.clearShow);
    }
    half3 fallColor = ShadeFall(input, fall);
    half alpha = fall.alpha + bodyAlpha * (1 - fall.alpha);
    half3 color = (fallColor * fall.alpha + bodyColor * (bodyAlpha * (1 - fall.alpha))) / max(alpha, 1e-4);
    color = MixFog(color, input.surface.w);
    color = ApplyLoogaAtmosphereFog(color, input.positionWS);
    return half4(color, alpha);
    #endif
}

// Depth of the solid parts of the drop: the jet and the lumps of its foam shell, where the white water is
// mostly opaque. Effects behind them stay hidden. Depth Push Back moves the depth along the view ray. Only the
// alpha of the white water is used, so the compiler drops the light.
float FallDepthFragment(Varyings input) : SV_Depth
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    clip(_FallDepthEnd - input.sheet.z);
    clip(EvaluateFall(input).alpha - 0.5);
    float3 fromCamera = input.positionWS - GetCameraPositionWS();
    float distance = length(fromCamera);
    // A pull toward the camera stops half a meter in front of it.
    float push = max(_FallDepthPushBack, 0.5 - distance);
    float4 positionCS = TransformWorldToHClip(input.positionWS + fromCamera / max(distance, 1e-4) * push);
    return positionCS.z / positionCS.w;
}
#else
// Only fall materials draw the soft depth.
float FallDepthFragment(Varyings input) : SV_Depth
{
    clip(-1);
    return 0;
}
#endif

#endif
