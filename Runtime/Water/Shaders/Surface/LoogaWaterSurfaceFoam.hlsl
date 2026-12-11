#ifndef LOOGA_WATER_SURFACE_FOAM_INCLUDED
#define LOOGA_WATER_SURFACE_FOAM_INCLUDED

// Surface foam: how much foam a pixel has (shore, contact, flow, crest, simulation) and the foam
// detail texture that gives the foam its clumps and bubbles.

half4 FoamDetail(float2 grid)
{
    return SAMPLE_TEXTURE2D(_FoamDetailMap, sampler_FoamDetailMap, Rotate(grid, 0.37) / _FoamDetailSize);
}

// One sample of the foam detail for a vertex of the hex grid: the texture turned by a random angle and
// shifted by a random offset around the vertex center. The coordinates stay small near the center, and the
// gradients come from the full coordinates, so the mip level is right.
half4 HexFoamSample(float2 uv, float2 uvDx, float2 uvDy, float2 vertex)
{
    float2 random = LoogaFoamHash(vertex + 311.0);
    float s, c;
    sincos(random.x * 6.2831853, s, c);
    float2x2 turn = float2x2(c, -s, s, c);
    // The center of the vertex in texture coordinates (inverse of the skew in HexFoamDetail).
    float2 center = float2(vertex.x + vertex.y * 0.5, vertex.y * 0.8660254) / (3.4641016 * HexFoamCells);
    return SAMPLE_TEXTURE2D_GRAD(_FoamDetailMap, sampler_FoamDetailMap, mul(turn, uv - center) + random,
        mul(turn, uvDx), mul(turn, uvDy));
}

// Foam detail without a visible repeat (hex tiling, Mikkelsen 2022). Each vertex of a triangle grid shows
// the texture with its own turn and offset, and the three vertices around a point blend with sharpened
// weights, so most of the surface shows one sample with clear bubbles. The result has the contrast of one
// sample. A tiling texture at this small size showed the same clump shapes in rows.
half4 HexFoamDetail(float2 uv)
{
    float2 uvDx = ddx(uv);
    float2 uvDy = ddy(uv);
    float2 skewed = float2(uv.x - uv.y * 0.57735027, uv.y * 1.15470054) * (3.4641016 * HexFoamCells);
    float2 base = floor(skewed);
    float3 local = float3(skewed - base, 0);
    local.z = 1 - local.x - local.y;
    float upper = step(0, -local.z);
    float flip = 2 * upper - 1;
    float3 weights = float3(-local.z * flip, upper - local.y * flip, upper - local.x * flip);
    weights = pow(max(weights, 0), HexFoamSharpness);
    weights /= weights.x + weights.y + weights.z;
    half4 detail = (HexFoamSample(uv, uvDx, uvDy, base + upper) - 0.5) * weights.x;
    detail += (HexFoamSample(uv, uvDx, uvDy, base + float2(upper, 1 - upper)) - 0.5) * weights.y;
    detail += (HexFoamSample(uv, uvDx, uvDy, base + float2(1 - upper, upper)) - 0.5) * weights.z;
    return detail * rsqrt(dot(weights, weights)) + 0.5;
}

// One flow phase of the current foam detail, moved by an offset along the flow. The hex grid moves with
// the texture, so the shapes do not change while they move.
half4 CurrentFoamPhase(float2 grid, float2 offset)
{
    return HexFoamDetail(Rotate(grid - offset, 0.37) / (_FoamDetailSize * CurrentFoamScale));
}

// Foam detail in a current. All its samples use one flow cycle of fixed length. A cycle that became
// shorter in fast water (to move the texture at most half a tile) restarted the detail up to 16 times per
// second, and the foam jittered back and forth. The clumps (R) are mostly flat, so the foam shapes come
// from the foam simulation, which carries them with the current. The bubbles (G) keep their fine detail.
half4 CurrentFoamDetail(float2 grid, FlowPhases phases)
{
    half4 detail = (CurrentFoamPhase(grid, phases.offset0) - 0.5) * phases.weight0 +
        (CurrentFoamPhase(grid, phases.offset1) - 0.5) * phases.weight1;
    // The blend of two phases has less contrast. Raise it again, so the contrast does not pulse.
    detail = saturate(detail * (CurrentFoamContrast *
        rsqrt(phases.weight0 * phases.weight0 + phases.weight1 * phases.weight1)) + 0.5);
    detail.r = lerp(0.5, detail.r, CurrentFoamClumps);
    return detail;
}

// Foam coverage from 0 to 1: the shore band, the contact line, open water patches, the wave crests and
// fast water. The shore band uses the distance to the water edge from the shore map of the water body.
// Where the outline of the body cuts through water (shore map depth -1 outside the mesh), there is no foam,
// so the straight outline does not show. In the foam simulation window of the body, the simulated foam
// replaces the shore band and the fast water foam. The surge (0 to 1, 0.5 = calm) is the wave height at the
// pixel: a crest that reaches an object or the shore widens the shore band and thickens the contact line,
// and a trough thins them.
// shorePoint: world XZ where the shore band is measured. On the ocean it is the moved position of the pixel, so
// the band stays at the real water edge when the surface slides up and down the shore with the swash.
// Simulated foam blurred over a radius in metres: the point and two rings of four samples.
half BlurredFoamSim(float2 uv, float radius)
{
    half foam = SAMPLE_TEXTURE2D_LOD(_FoamSim, sampler_FoamSim, uv, 0).r;
    [branch] if (radius > 0.25)
    {
        float2 inner = radius * 0.5 * _FoamSimRect.zw;
        float2 outer = radius * 0.7071 * _FoamSimRect.zw;
        half ring = SAMPLE_TEXTURE2D_LOD(_FoamSim, sampler_FoamSim, uv + float2(inner.x, 0), 0).r +
            SAMPLE_TEXTURE2D_LOD(_FoamSim, sampler_FoamSim, uv - float2(inner.x, 0), 0).r +
            SAMPLE_TEXTURE2D_LOD(_FoamSim, sampler_FoamSim, uv + float2(0, inner.y), 0).r +
            SAMPLE_TEXTURE2D_LOD(_FoamSim, sampler_FoamSim, uv - float2(0, inner.y), 0).r +
            SAMPLE_TEXTURE2D_LOD(_FoamSim, sampler_FoamSim, uv + outer, 0).r +
            SAMPLE_TEXTURE2D_LOD(_FoamSim, sampler_FoamSim, uv - outer, 0).r +
            SAMPLE_TEXTURE2D_LOD(_FoamSim, sampler_FoamSim, uv + float2(outer.x, -outer.y), 0).r +
            SAMPLE_TEXTURE2D_LOD(_FoamSim, sampler_FoamSim, uv - float2(outer.x, -outer.y), 0).r;
        foam = foam / 9 + ring / 9;
    }
    return foam;
}

// simBlur: radius in metres over which the simulated foam blurs. Far away a plume edge was only a few pixels
// wide and looked cut out; the blur grows with the view distance, so the foam fades out softly.
// contactStep: change of the contact depth from one pixel to the next (see EdgeFilterPixels).
half FoamCoverage(float2 grid, float2 shorePoint, float2 flow, float time, float contactDepth,
    float waterDepth, float crestHeight, float fast, half whiteWater, half surge, bool oceanWaves,
    float simBlur, float contactStep)
{
    half surgeScale = lerp(0.4, 1.6, surge);
    // Large patches along the shore and on open water, so the band width is not the same everywhere. A
    // low mip of the clump channel is smooth, and its values spread evenly around 0.5.
    half patches = LoogaFoamPatches(SAMPLE_TEXTURE2D_LOD(_FoamDetailMap, sampler_FoamDetailMap,
        LoogaFoamPatchUV(grid, _FoamDetailSize), 3).r);
    half shore;
    half outline = 1;
    float2 shoreUV = (shorePoint - _ShoreMapRect.xy) * _ShoreMapRect.zw;
    // A body that runs far past its shores has the texture only in its detail area.
    [branch] if (_ShoreMapRect.z > 0 && all(shoreUV > 0) && all(shoreUV < 1))
    {
        // On the ocean the shore band moves with the swash, so its edge must be a smooth curve.
        half2 shoreData = oceanWaves ?
            OceanShore(shorePoint, shoreUV) :
            SAMPLE_TEXTURE2D_LOD(_ShoreMap, sampler_ShoreMap, shoreUV, 0).rg;
        half shoreDistance = shoreData.r;
        // Outside the mesh (depth -1) the foam stops only where the ground is still under water, which
        // is an outline through open water. Over dry ground the foam goes on to the water edge, so a coarse
        // shore texture does not cut it in texel steps.
        outline = lerp(1, saturate(shoreData.g * 4 + 2), saturate(shoreDistance * 0.5));
        // A band narrower than EdgeFilterPixels spreads over that width with its mean strength: the distance
        // and the band scale by the same share.
        float bandWidth = _ShoreFoamWidth * surgeScale * lerp(0.45, 1.4, patches);
        float bandStep = EdgeFilterPixels * max(abs(ddx(shoreDistance)), abs(ddy(shoreDistance)));
        float bandShare = bandWidth / max(bandWidth, bandStep);
        shore = LoogaShoreBand(shoreDistance * bandShare, patches, time, _ShoreFoamWidth * surgeScale,
            _ShoreFoamPulse) * bandShare;
    }
    else
    {
        shore = 1 - saturate(waterDepth / max(ShoreFoamDepth, 0.01));
    }
    // On the ocean the contact foam stays at its full width when the swash drains back, so the receding
    // water edge keeps a foam rim like the edge that runs up. Only the run-up widens it.
    half contactScale = oceanWaves ? lerp(1, 1.6, surge) : surgeScale;
    float contactWidth = max(_ContactFoamDepth * contactScale, 0.01);
    float contactShare = contactWidth / max(contactWidth, EdgeFilterPixels * contactStep);
    half contact = (1 - saturate(contactDepth * contactShare / contactWidth)) * contactShare;
    half crest = saturate((crestHeight - CrestFoamStart) / max(1 - CrestFoamStart, 0.01)) * _CrestFoam;
    half open = _SurfaceFoam * smoothstep(0.35, 0.85, patches);
    half moving = max(shore * _ShoreFoam, fast * _FastFoam);
    [branch] if (_FoamSimRect.z > 0)
    {
        // The simulation steps 20 times per second. Its foam moves on with the flow since the last step, so
        // fast foam does not move in jumps.
        float2 simUV = (grid - flow * _FoamSimAge - _FoamSimRect.xy) * _FoamSimRect.zw;
        // The simulation fades out over the last metres inside its window, so its edge does not show.
        // A side at the body edge does not fade (_FoamSimFade 0), so the foam goes on to a joined body.
        float2 fadeWidth = _FoamSimRect.zw * FoamSimEdgeFade;
        float2 low = lerp(1, simUV / fadeWidth, _FoamSimFade.xy);
        float2 high = lerp(1, (1 - simUV) / fadeWidth, _FoamSimFade.zw);
        float2 edge = saturate(min(low, high));
        half simulated = BlurredFoamSim(simUV, simBlur);
        // Slow open water far from a shore, such as a sea drift, has no trails to show. There the
        // simulated spots only made a patch around the camera, so the shader foam stays.
        half active = saturate(max(shore * 4, smoothstep(FoamSimFastStart, FoamSimFastFull, fast)));
        // With ocean waves the simulation carries the foam of fast water and of falling water with the
        // current, so in its window it replaces the fast water foam of the shader. The shore band of the
        // swash stays.
        moving = oceanWaves ? max(shore * _ShoreFoam, lerp(fast * _FastFoam, simulated, edge.x * edge.y)) :
            lerp(moving, simulated, edge.x * edge.y * active);
    }
    // White water of rapids and cascades stays also where the simulation replaces the shader foam. The
    // large patches break it up, so a cascade shows white streaks with darker water between them.
    moving = max(moving, whiteWater * lerp(0.45, 1.2, patches));
    half coverage = max(max(moving, contact * _ContactFoam), max(crest, open));
    return saturate(coverage) * outline;
}

// Foam amount from the foam detail texture for a coverage from 0 to 1. All foam uses it: whitecaps, the
// shore band, the contact line and fast water. The clumps (R) and the bubbles (G) use the coverage as their
// threshold, so the foam breaks into clumps and loose bubbles at its edges and is solid only where it is
// dense. Clumps grow faster than the coverage (between the coverage and its square), so thin foam is mostly
// bubbles and small clumps, not large blotches. The edges are soft, thin foam is partly clear, and the
// bubbles vary the brightness.
half FoamFromDetail(half4 detail, half coverage)
{
    half softness = max(FoamSoftness, 0.05) * 2;
    half clumps = saturate((detail.r - 1 + coverage * (0.6 + 0.55 * coverage)) / softness);
    half bubbles = saturate((detail.g - 1 + coverage) / softness);
    return max(clumps, bubbles * 0.9) * saturate(coverage * 5) * lerp(0.55, 1, coverage) *
        lerp(0.8, 1, detail.g);
}

#endif
