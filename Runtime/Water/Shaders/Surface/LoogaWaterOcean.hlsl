#ifndef LOOGA_WATER_OCEAN_INCLUDED
#define LOOGA_WATER_OCEAN_INCLUDED

// The open sea (keyword _OCEAN_WAVES): reads the FFT wave cascades of LoogaOceanWaves for the vertex
// displacement, the normal and the whitecap foam, and the near grid that replaces the mesh close to the camera.

// Share of the wave height of a cascade at a water depth: 0 at the water edge, 1 at the full wave depth of
// the cascade. The full wave depth scales with the tile size, so short waves keep moving in shallow water.
float OceanDepthWeight(float depth, float tileSize)
{
    float fullDepth = OceanShoreDepth * tileSize / max(_LoogaOceanCascades[0].w, 1);
    return saturate(depth / max(fullDepth, 0.01));
}

// Smooth value noise from 0 to 1 with cells of one unit. The integer hash keeps its precision at large world
// coordinates.
float OceanBlendNoise(float2 position)
{
    float2 cell = floor(position);
    float2 f = position - cell;
    f = f * f * (3 - 2 * f);
    uint2 c = (uint2)(int2)cell;
    uint4 h = uint4(c.x, c.x + 1, c.x, c.x + 1) * 0x8da6b343u ^ uint4(c.y, c.y, c.y + 1, c.y + 1) * 0xd8163841u;
    h = (h ^ (h >> 16)) * 0x7feb352du;
    h = (h ^ (h >> 15)) * 0x846ca68bu;
    h ^= h >> 16;
    float4 v = (h & 0xFFFFFF) / 16777215.0;
    return lerp(lerp(v.x, v.y, f.x), lerp(v.z, v.w, f.x), f.y);
}

// Sample positions of a cascade at a world point. Each cascade tile turns by its own angle (LoogaOceanWaves turns the
// wind of its spectrum the other way), so the tile grids of the cascades do not line up. A second sample, offset in
// the tile, mixes in by a world noise of a few tiles, so the repeat of one tile breaks up. The weights keep the
// variance of zero-mean fields (histogram-preserving blend, Heitz and Neyret 2018).
struct OceanTaps
{
    float2 uvA;
    float2 uvB;
    // Weights of the two samples. Zero-mean fields use them as they are, positive fields use weight / norm.
    float weightA;
    float weightB;
    float norm;
};

OceanTaps OceanTapsAt(float2 grid, int cascade)
{
    float4 turn = _LoogaOceanCascadeTurn[cascade];
    float4 info = _LoogaOceanCascades[cascade];
    OceanTaps taps;
    taps.uvA = float2(turn.x * grid.x - turn.y * grid.y, turn.y * grid.x + turn.x * grid.y) * info.x;
    taps.uvB = taps.uvA + turn.zw;
    float b = _LoogaOceanParams.z > 0.5 ?
        smoothstep(0.3, 0.7, OceanBlendNoise(grid * (info.x / 3.1) + cascade * 17.3)) : 0;
    float a = 1 - b;
    taps.norm = rsqrt(a * a + b * b);
    taps.weightA = a * taps.norm;
    taps.weightB = b * taps.norm;
    return taps;
}

// A vector in the turned tile of a cascade, in world XZ.
float2 OceanTileToWorld(float2 value, int cascade)
{
    float4 turn = _LoogaOceanCascadeTurn[cascade];
    return float2(turn.x * value.x + turn.y * value.y, turn.x * value.y - turn.y * value.x);
}

// A world XZ vector in the turned tile of a cascade.
float2 OceanWorldToTile(float2 value, int cascade)
{
    float4 turn = _LoogaOceanCascadeTurn[cascade];
    return float2(turn.x * value.x - turn.y * value.y, turn.y * value.x + turn.x * value.y);
}

// Ocean displacement at a vertex. Each cascade reads the mip level whose texels are about one vertex
// spacing wide, so the mesh moves only with the waves that its vertices resolve. A wider texel blurs the
// crests and makes them round. Each cascade fades in shallow water with its own depth weight.
float3 OceanDisplacement(float2 grid, float spacing, float depth)
{
    float3 displacement = 0;
    [unroll] for (int cascade = 0; cascade < 4; cascade++)
    {
        float4 info = _LoogaOceanCascades[cascade];
        [branch] if (cascade < _LoogaOceanParams.x && info.y > 0)
        {
            float mip = max(0, log2(spacing * _LoogaOceanParams.y * info.x));
            OceanTaps taps = OceanTapsAt(grid, cascade);
            float3 tileDisplacement = 0;
            [branch] if (taps.weightA > 0.001)
            {
                tileDisplacement += SAMPLE_TEXTURE2D_ARRAY_LOD(_LoogaOceanDisplacement, sampler_LoogaOceanDisplacement,
                    taps.uvA, cascade, mip).xyz * taps.weightA;
            }
            [branch] if (taps.weightB > 0.001)
            {
                tileDisplacement += SAMPLE_TEXTURE2D_ARRAY_LOD(_LoogaOceanDisplacement, sampler_LoogaOceanDisplacement,
                    taps.uvB, cascade, mip).xyz * taps.weightB;
            }
            tileDisplacement.xz = OceanTileToWorld(tileDisplacement.xz, cascade);
            displacement += tileDisplacement * (info.y * OceanDepthWeight(depth, info.w));
        }
    }
    return displacement;
}

// Outside the shore map, the coverage mask of the body tells where it has water. A body without a mask
// takes all ground outside the shore map for open water.
bool OceanCoverage(float2 grid)
{
    if (_OceanCoverageRect.z <= 0) return true;
    float2 uv = (grid - _OceanCoverageRect.xy) * _OceanCoverageRect.zw;
    if (any(uv <= 0) || any(uv >= 1)) return _OceanCoverageOpen > 0.5;
    return SAMPLE_TEXTURE2D_LOD(_OceanCoverageMap, sampler_OceanCoverageMap, uv, 0).r > 0.5;
}

// True when the opaque ground behind the pixel is near or above the water level. False over sky.
bool GroundNearWater(float4 positionCS, float waterHeight)
{
    float2 screenUV = GetNormalizedScreenSpaceUV(positionCS);
    float rawDepth = WaterSceneDepth(screenUV);
    #if UNITY_REVERSED_Z
    if (rawDepth <= 0) return false;
    #else
    if (rawDepth >= 1) return false;
    #endif
    float groundHeight = ComputeWorldSpacePosition(screenUV, rawDepth, UNITY_MATRIX_I_VP).y;
    return waterHeight - groundHeight < GridDryDrop;
}

// The near grid draws inside its radius and only over the water of the surface mesh (shore map depth -1 =
// outside the mesh). The surface mesh draws outside the radius.
void OceanGridClip(float2 grid, float4 positionCS, float waterHeight, float2 weld)
{
    if (_LoogaOceanGrid.w <= 0) return;
    bool inside = distance(grid, _LoogaOceanGrid.xy) < _LoogaOceanGrid.z;
    if (_OceanGridMesh > 0.5)
    {
        float2 shoreUV = (grid - _ShoreMapRect.xy) * _ShoreMapRect.zw;
        bool covered = _ShoreMapRect.z > 0 && all(shoreUV > 0) && all(shoreUV < 1);
        // The grid also draws over the dry ground next to the water: the ground hides it where it is above
        // the water, so the water edge is where the ground meets the surface and not the outline of the
        // coarse shore texture. It does not draw over open water past the outline of the body, and not
        // past a crest or a cliff edge, where the ground falls away below the water.
        half2 shore = covered ? SAMPLE_TEXTURE2D_LOD(_ShoreMap, sampler_ShoreMap, shoreUV, 0).rg : 0;
        bool dryMargin = shore.g <= -0.5 && shore.r < 0 && shore.r > -GridDryMargin;
        bool water = covered
            ? shore.g > -0.5 || dryMargin && GroundNearWater(positionCS, waterHeight)
            : OceanCoverage(grid);
        // At a weld the grid ends exactly on the weld line, where the fall sheet starts.
        if (weld.y > 0.5 && weld.x > -WeldGridReach) water = weld.x <= 0;
        clip(inside && water ? 1 : -1);
    }
    else
    {
        clip(inside ? -1 : 1);
    }
}

// Share of the wave displacement at the handover between the near grid and the surface mesh. The two meshes resolve
// different waves, so their edges at the radius moved apart and opened gaps. Both calm to the rest surface at the
// radius and meet there: the grid over its outer band, the surface mesh over a band just outside the radius that is
// at least two vertex spacings wide, so its long triangles across the radius also arrive calm.
float OceanGridHandoverCalm(float2 grid, float spacing)
{
    if (_LoogaOceanGrid.w <= 0) return 1;
    float radius = max(_LoogaOceanGrid.z, 1.0);
    float distanceToCentre = distance(grid, _LoogaOceanGrid.xy);
    if (_OceanGridMesh > 0.5) return 1 - smoothstep(radius * (1 - GridHandoverBand), radius, distanceToCentre);
    return smoothstep(radius, radius + max(radius * GridHandoverBand, 2 * spacing), distanceToCentre);
}

// Foam of one cascade, read as GodotOceanWaves reads it. Where a texel covers more than 0.1 m, the read is bicubic.
// Where the texels are dense, the read is bilinear. The mips stay, so far foam does not alias.
float OceanFoamAt(float2 uv, int cascade, float2 uvDx, float2 uvDy, float texelsPerMetre)
{
    float bilinear = SAMPLE_TEXTURE2D_ARRAY_GRAD(_LoogaOceanFoam, sampler_LoogaOceanFoam, uv, cascade, uvDx, uvDy).r;
    float share = min(1, texelsPerMetre * 0.1);
    float foam = bilinear;
    [branch] if (share < 1)
    {
        float size = _LoogaOceanParams.y;
        float2 texel = uv * size + 0.5;
        float2 fraction = frac(texel);
        float4 wx = CubicWeights(fraction.x);
        float4 wy = CubicWeights(fraction.y);
        float4 g = float4(wx.xz + wx.yw, wy.xz + wy.yw);
        float4 h = (float4(wx.yw, wy.yw) / g + float2(-1.5, 0.5).xyxy + floor(texel).xxyy) / size;
        float2 w = g.xz / (g.xz + g.yw);
        float bicubic = lerp(
            lerp(SAMPLE_TEXTURE2D_ARRAY_GRAD(_LoogaOceanFoam, sampler_LoogaOceanFoam, h.yw, cascade, uvDx, uvDy).r,
                SAMPLE_TEXTURE2D_ARRAY_GRAD(_LoogaOceanFoam, sampler_LoogaOceanFoam, h.xw, cascade, uvDx, uvDy).r,
                w.x),
            lerp(SAMPLE_TEXTURE2D_ARRAY_GRAD(_LoogaOceanFoam, sampler_LoogaOceanFoam, h.yz, cascade, uvDx, uvDy).r,
                SAMPLE_TEXTURE2D_ARRAY_GRAD(_LoogaOceanFoam, sampler_LoogaOceanFoam, h.xz, cascade, uvDx, uvDy).r,
                w.x),
            w.y);
        foam = lerp(bicubic, bilinear, share);
    }
    return foam;
}

// Ocean normal from all cascades. fade (0 to 1) scales the slopes with the distance. variance is the slope variance
// that the normal lost to the mips and to the fade (sum of both axes). The light lobe takes it back (LEAN mapping;
// Bruneton, Neyret and Holzschuch 2010), so far waves stay visible as a wider highlight and not as a flat mirror.
half3 OceanNormal(float2 grid, float strength, float fade, float weight, float depth, out float crest, out float foam,
    out float variance)
{
    float2 slope = 0;
    float height = 0;
    foam = 0;
    variance = 0;
    float2 gridDx = ddx(grid);
    float2 gridDy = ddy(grid);
    [unroll] for (int cascade = 0; cascade < 4; cascade++)
    {
        float4 info = _LoogaOceanCascades[cascade];
        [branch] if (cascade < _LoogaOceanParams.x)
        {
            OceanTaps taps = OceanTapsAt(grid, cascade);
            float2 uvDx = OceanWorldToTile(gridDx, cascade) * info.x;
            float2 uvDy = OceanWorldToTile(gridDy, cascade) * info.x;
            float depthWeight = OceanDepthWeight(depth, info.w);
            float texelsPerMetre = _LoogaOceanParams.y * info.x;
            // The squared slopes (zw) blend with the squared weights, so the blend keeps their mean.
            float4 derivatives = 0;
            float waveHeight = 0;
            float cascadeFoam = 0;
            [branch] if (taps.weightA > 0.001)
            {
                float4 tap = SAMPLE_TEXTURE2D_ARRAY_GRAD(_LoogaOceanDerivatives, sampler_LoogaOceanDerivatives,
                    taps.uvA, cascade, uvDx, uvDy);
                derivatives += float4(tap.xy * taps.weightA, tap.zw * (taps.weightA * taps.weightA));
                waveHeight += SAMPLE_TEXTURE2D_ARRAY_GRAD(_LoogaOceanDisplacement, sampler_LoogaOceanDisplacement,
                    taps.uvA, cascade, uvDx, uvDy).y * taps.weightA;
                cascadeFoam += OceanFoamAt(taps.uvA, cascade, uvDx, uvDy, texelsPerMetre) * taps.weightA / taps.norm;
            }
            [branch] if (taps.weightB > 0.001)
            {
                float4 tap = SAMPLE_TEXTURE2D_ARRAY_GRAD(_LoogaOceanDerivatives, sampler_LoogaOceanDerivatives,
                    taps.uvB, cascade, uvDx, uvDy);
                derivatives += float4(tap.xy * taps.weightB, tap.zw * (taps.weightB * taps.weightB));
                waveHeight += SAMPLE_TEXTURE2D_ARRAY_GRAD(_LoogaOceanDisplacement, sampler_LoogaOceanDisplacement,
                    taps.uvB, cascade, uvDx, uvDy).y * taps.weightB;
                cascadeFoam += OceanFoamAt(taps.uvB, cascade, uvDx, uvDy, texelsPerMetre) * taps.weightB / taps.norm;
            }
            slope += OceanTileToWorld(derivatives.xy, cascade) * info.z;
            variance += info.z * info.z * max(0, derivatives.z + derivatives.w - fade * fade * dot(derivatives.xy,
                derivatives.xy));
            height += waveHeight * (info.y * depthWeight);
            foam += cascadeFoam * depthWeight;
        }
    }
    crest = clamp(height * weight / max(_OceanCrestHeight, 0.01), -1, 1);
    foam *= saturate(weight);
    float scale = weight * strength * saturate(depth / max(OceanRippleDepth, 0.01));
    slope *= scale * fade;
    variance *= scale * scale;
    return normalize(half3(-slope.x, 1, -slope.y));
}

#endif
