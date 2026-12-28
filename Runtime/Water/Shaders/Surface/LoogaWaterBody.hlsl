#ifndef LOOGA_WATER_BODY_INCLUDED
#define LOOGA_WATER_BODY_INCLUDED

// Water bodies and channels (lakes, rivers, sea): the vertex function and ShadeBody, which puts the
// waves, normals, depth, foam and light of one pixel together.

Varyings BodyVertex(Attributes input)
{
    Varyings output = (Varyings)0;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_TRANSFER_INSTANCE_ID(input, output);
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    float3 positionWS = TransformObjectToWorld(input.positionOS.xyz);
    float2 grid = positionWS.xz;
    // The near grid has no flow of its own. It reads the flow of the surface from the shore map.
    [branch] if (_OceanGridMesh > 0.5)
    {
        float2 shoreUV = (grid - _ShoreMapRect.xy) * _ShoreMapRect.zw;
        bool covered = _ShoreMapRect.z > 0 && all(shoreUV > 0) && all(shoreUV < 1);
        input.flow.xy = covered ? SAMPLE_TEXTURE2D_LOD(_ShoreMap, sampler_ShoreMap, shoreUV, 0).ba : 0;
    }
    // The mesh moves only with the waves that its vertices resolve. The fragment adds all waves that the
    // pixels resolve to the normal.
    float3 offset = 0;
    float3 tangent = float3(1, 0, 0);
    float3 binormal = float3(0, 0, 1);
    float crest = 0;
    float time = _Time.y;
    float spacing = max(input.flow.w, 0.1);
    float calm = FlowWaveWeight(input.flow.xy, input.regime.x);
    // Height of the shore waves and the run-up at the vertex, with the edge lift. The fragment compares it
    // with the same height at the pixel.
    float vertexShoreHeight = 0;
    bool ocean = false;
    #if defined(_OCEAN_WAVES)
    ocean = _LoogaOceanParams.x > 0;
    [branch] if (ocean)
    {
        offset = OceanDisplacement(grid, spacing, OceanWaterDepth(grid)) * (calm * OceanHeight);
        ShoreWave shoreWave = ShoreWaveAt(grid, _LoogaOceanTime);
        offset += float3(shoreWave.offset.x, shoreWave.height, shoreWave.offset.y) * calm;
        // The run-up fades out before the edge of the near grid, so the surface mesh outside it needs none.
        // It does not calm in a current: the terrain wets the ground for the same run-up.
        float gridFade = LoogaSwashGridFade(grid);
        offset += float3(shoreWave.runUpShift.x, shoreWave.runUp, shoreWave.runUpShift.y) * gridFade;
        // On a flat beach the water edge is where two almost parallel surfaces meet, so it shows the
        // triangles of the mesh. The mesh rises a little at the edge, and the fragment cuts the edge at the
        // height of the waves at the pixel, which gives a smooth curve.
        float edgeLift = 0.06 * shoreWave.edge * gridFade;
        offset.y += edgeLift;
        vertexShoreHeight = shoreWave.height * calm + shoreWave.runUp * gridFade + edgeLift;
    }
    #endif
    [branch] if (!ocean)
    {
        // A wave moves the mesh only where its height is at least about a pixel (LoogaWaveDisplacementWeight). Far
        // away the waves moved the surface and the water edge by less than a pixel, which showed only as flicker.
        // The normals of the fragment still show them. Pixel size across the view at the vertex, in meters:
        float pixelSize = 2 * length(_WorldSpaceCameraPos - positionWS) / (abs(UNITY_MATRIX_P._m11) * _ScreenParams.y);
        LoogaGerstnerWave(_WaveA, grid, time, _WaveScale, LoogaWaveMeshWeight(_WaveA.w, spacing) *
            LoogaWaveDisplacementWeight(_WaveA, _WaveScale, pixelSize) * calm, offset, tangent, binormal, crest);
        LoogaGerstnerWave(WaveB, grid, time, _WaveScale, LoogaWaveMeshWeight(WaveB.w, spacing) *
            LoogaWaveDisplacementWeight(WaveB, _WaveScale, pixelSize) * calm, offset, tangent, binormal, crest);
        LoogaGerstnerWave(_WaveC, grid, time, _WaveScale, LoogaWaveMeshWeight(_WaveC.w, spacing) *
            LoogaWaveDisplacementWeight(_WaveC, _WaveScale, pixelSize) * calm, offset, tangent, binormal, crest);
        LoogaGerstnerWave(_WaveD, grid, time, _WaveScale, LoogaWaveMeshWeight(_WaveD.w, spacing) *
            LoogaWaveDisplacementWeight(_WaveD, _WaveScale, pixelSize) * calm, offset, tangent, binormal, crest);
    }
    // Boils of fast water. Only a fine mesh follows them; the fragment adds their light everywhere.
    offset.y += Turbulence(grid, input.flow.xy, input.regime.x, time).x *
        (1 - smoothstep(BoilMeshSpacing, BoilMeshSpacingEnd, spacing));
    // Toward a weld line the surface calms, so it meets the fall sheet at the same points.
    float weldCalm = WeldDisplacementCalm(WeldLipDistance(WaterWeld(grid)));
    offset *= weldCalm;
    vertexShoreHeight *= weldCalm;
    #if defined(_OCEAN_WAVES)
    // At the near grid radius both meshes calm to the rest surface, so their cut edges meet without a gap.
    float handoverCalm = OceanGridHandoverCalm(grid, spacing);
    offset *= handoverCalm;
    vertexShoreHeight *= handoverCalm;
    #endif
    positionWS += offset;

    output.positionWS = positionWS;
    output.normalWS = half3(0, 1, 0);
    output.positionCS = TransformWorldToHClip(positionWS);
    output.surface = float4(grid, vertexShoreHeight, ComputeFogFactor(output.positionCS.z));
    output.flow = float4(input.flow.xyz, positionWS.y - offset.y);
    output.regime = input.regime.xy;
    return output;
}

// Values of the body surface at a pixel.
struct BodyInput
{
    float3 positionWS;
    float4 positionCS;
    // World XZ before the waves move the vertex.
    float2 grid;
    float2 flow;
    float flowAlpha;
    // Surface height before the waves.
    float surfaceHeight;
    float2 regime;
    // Height of the shore waves at the vertex (see the edge lift).
    float vertexShoreHeight;
    // Distance upstream of the brink of a welded fall, in meters. Large without a weld.
    float lipDistance;
    // World normal of the flat surface: up for a body, the sheet normal on a fall sheet.
    half3 up;
};

// Values that every step of ShadeBody uses.
struct BodyContext
{
    float3 positionWS;
    float2 grid;
    float time;
    half3 view;
    // Distance to the camera in meters, and 0 to 1 up to the Detail Fade Distance.
    float distance;
    float far;
    // Size of the pixel on the water in meters, as the texture filter averages it (see GetBodyContext).
    float footprint;
    // World XZ flow in meters per second, and 0 (slow) to 1 (fast or turbulent water).
    float2 flow;
    float fast;
    // True where the FFT ocean waves are on.
    bool oceanWaves;
    // 0 = calm wind slick, 1 = rough patch.
    float slickMask;
    // Toward the brink of a welded fall: calming of the normals and of the vertex waves, and the rush, 0 to 1.
    float normalCalm;
    float displacementCalm;
    float rush;
};

// Step 1: the values of the pixel that all later steps use.
BodyContext GetBodyContext(BodyInput input)
{
    float3 positionWS = input.positionWS;
    float2 grid = input.grid;
    float time = _Time.y;
    half3 view = GetWorldSpaceNormalizeViewDir(positionWS);
    float distance = length(_WorldSpaceCameraPos - positionWS);
    float far = saturate(distance / max(_DetailFadeDistance, 1));
    // The long axis of the pixel footprint on the water, and the short axis but at least 1/8 of the long one (8x
    // anisotropic filtering).
    float footprintX = length(ddx(grid));
    float footprintY = length(ddy(grid));
    float footprintLong = max(footprintX, footprintY);
    float footprint = sqrt(footprintLong * max(min(footprintX, footprintY), footprintLong * 0.125));
    float2 flow = input.flow;
    float fast = max(saturate(length(flow) / max(_FastSpeed, 0.01)), input.regime.x * RegimeTurbulence);
    // The ocean waves give every slope from their spectra, so the ocean path has no tiling detail
    // normals. Their fixed patterns made the sea look lumpy.
    bool oceanWaves = false;
    #if defined(_OCEAN_WAVES)
    oceanWaves = _LoogaOceanParams.x > 0;
    #endif
    float slickMask = WindSlick(grid, flow, fast, time, oceanWaves);
    // Toward the brink of a welded fall the waves calm, the same on the body and on the sheet.
    float normalCalm = WeldNormalCalm(input.lipDistance);
    float displacementCalm = WeldDisplacementCalm(input.lipDistance);
    float rush = WeldRush(input.lipDistance);
    BodyContext c;
    c.positionWS = positionWS;
    c.grid = grid;
    c.time = time;
    c.view = view;
    c.distance = distance;
    c.far = far;
    c.footprint = footprint;
    c.flow = flow;
    c.fast = fast;
    c.oceanWaves = oceanWaves;
    c.slickMask = slickMask;
    c.normalCalm = normalCalm;
    c.displacementCalm = displacementCalm;
    c.rush = rush;
    return c;
}

// The surface normal of the pixel and what the waves give the foam, the edge and the light.
struct BodyWaves
{
    // The lit normal (waves and detail), the wave normal alone, and the normal of the Fresnel term.
    half3 normal;
    half3 waveNormal;
    half3 fresnelNormal;
    // Normal of the waves that the screen-space reflection lookup follows (see WaveNormal).
    half3 screenReflectionNormal;
    // Screen derivatives of the lit normal, and the normal variance (normal AA and ocean slope variance).
    float3 normalDx;
    float3 normalDy;
    float normalVariance;
    float oceanVariance;
    // Crest height from -1 to 1, and the height that the crest foam rule uses (-1 = no crest foam).
    float crestHeight;
    float crestFoamHeight;
    // Whitecap and surf foam of the ocean, the swash and the weight of the shore waves.
    half oceanCoverage;
    half swash;
    half shoreWaveWeight;
    // Height of the water at the pixel above the interpolated mesh, in meters.
    float edgeHeight;
    PlungeWave plungeWave;
    // Flow phases of the detail normals. The foam detail uses them too.
    FastPhases phases;
};

// Step 2: detail normals (flow maps), wind or ocean waves, plunge waves and boils.
BodyWaves GetBodyWaves(BodyInput input, BodyContext c)
{
    float3 positionWS = c.positionWS;
    float2 grid = c.grid;
    float time = c.time;
    half3 view = c.view;
    float distance = c.distance;
    float far = c.far;
    float2 flow = c.flow;
    float fast = c.fast;
    bool oceanWaves = c.oceanWaves;
    float slickMask = c.slickMask;
    float normalCalm = c.normalCalm;
    float displacementCalm = c.displacementCalm;
    float rush = c.rush;

    // Detail normals: two drifting layers and a large layer move with the flow. Slopes add (partial
    // derivative blending). Fast water gets stronger detail normals and loses its own wind drift.
    float cycle = max(_FlowCycle, 0.1);
    FastPhases phases = GetFastPhases(flow, grid, time, cycle, DetailSizeA);
    float slick = lerp(1 - _SlickStrength, 1, slickMask);
    float detailFade = lerp(1, _FarDetail, far) * lerp(1, FastNormal, fast) * slick;
    float footprint = c.footprint;
    float2 slope = 0;
    // Slope variance of the detail that the pixels cannot show (see DetailLostVariance). A blend of two layers gets
    // the squared weights, the same as the slopes.
    float detailVariance = 0;
    [branch] if (!oceanWaves)
    {
        // The two layers drift in opposite directions at the same speed (half the difference of their drifts), so
        // the ripples change in place and the surface has no net drift. On fast water only the flow moves them.
        float2 drift = 0.5 * (_DetailDrift.xy - _DetailDrift.zw) * time * (1 - fast);
        slope = FastDetailSlope(grid, phases, drift, DetailSizeA, _DetailStrengthA, 0);
        slope += FastDetailSlope(grid, phases, -drift, DetailSizeB, _DetailStrengthB, 0.61);
        // Far away the near layers blend into the large copy of layer A, or into the far flow layer, which keeps its
        // own strength and moves visibly downstream.
        float farBlend = smoothstep(0.1, 0.8, far);
        float nearVariance = DetailLostVariance(footprint, DetailSizeA, _DetailStrengthA) +
            DetailLostVariance(footprint, DetailSizeB, _DetailStrengthB);
        [branch] if (_FarFlow > 0)
        {
            float farScale = lerp(1, FastNormal, fast) * slick;
            float2 farSlope = FarFlowSlope(grid, flow, time, distance, _FarFlow) * farScale;
            slope = lerp(slope * detailFade, farSlope, farBlend);
            detailVariance = Sq((1 - farBlend) * detailFade) * nearVariance +
                Sq(farBlend * farScale) * FarFlowLostVariance(footprint, distance, _FarFlow);
        }
        else
        {
            float2 farSlope = FastDetailSlope(grid, phases, drift, DetailSizeA * FarDetailScale,
                _DetailStrengthA, 1.13);
            slope = lerp(slope, farSlope, farBlend) * detailFade;
            detailVariance = (Sq(1 - farBlend) * nearVariance + Sq(farBlend) *
                DetailLostVariance(footprint, DetailSizeA * FarDetailScale, _DetailStrengthA)) * Sq(detailFade);
        }
        // The large layers move at the full flow speed over a longer cycle.
        FastPhases macroPhases = GetFastPhases(flow, grid, time, cycle * 2, MacroSize);
        slope += FastDetailSlope(grid, macroPhases, 0, MacroSize, _MacroStrength, -0.43) *
            lerp(0.75, 1, slick);
        slope += FastDetailSlope(grid, macroPhases, 0, SwellSize, _SwellStrength, 2.29) *
            lerp(0.7, 1, slick);
        detailVariance += DetailLostVariance(footprint, MacroSize, _MacroStrength) * Sq(lerp(0.75, 1, slick)) +
            DetailLostVariance(footprint, SwellSize, _SwellStrength) * Sq(lerp(0.7, 1, slick));
    }
    float crestHeight;
    // The crest foam rule uses this height. The ocean waves get whitecap foam from the folds instead.
    float crestFoamHeight;
    half oceanCoverage = 0;
    // Swash at the water edge from the shore waves, 0.5 without them.
    half swash = 0.5;
    half shoreWaveWeight = 0;
    // Height of the water at the pixel above the interpolated mesh, in meters (see the edge lift).
    float edgeHeight = 0;
    float waveStrength = lerp(1, _FarWaveNormal, smoothstep(0.1, 0.8, far)) * lerp(0.6, 1, slickMask);
    // Ocean slope variance that the normal lost (see OceanNormal). 0 off the ocean path.
    float oceanVariance = 0;
    float waveWeight = FlowWaveWeight(flow, input.regime.x) * normalCalm;
    half3 waveNormal;
    half3 screenReflectionNormal;
    #if defined(_OCEAN_WAVES)
    [branch] if (oceanWaves)
    {
        // The slopes fade with the distance to a small share, and the whitecaps fade too.
        float oceanFade = lerp(0.015, 1, exp(-_OceanNormalFalloff * distance));
        float cascadeFoam;
        waveNormal = OceanNormal(grid, lerp(0.6, 1, slickMask) * OceanNormalStrength, oceanFade,
            waveWeight * OceanHeight, OceanWaterDepth(grid), crestHeight, cascadeFoam, oceanVariance);
        oceanCoverage = smoothstep(0, 1, 0.75 * cascadeFoam) * exp(-OceanFoamFalloff * distance) *
            OceanFoam;
        // The shore waves add their slope, their height to the crest light and their surf foam.
        ShoreWave shoreWave = ShoreWaveAt(grid, _LoogaOceanTime);
        float2 shoreSlope = shoreWave.slope * (oceanFade * OceanNormalStrength * normalCalm);
        waveNormal = normalize(half3(waveNormal.x / waveNormal.y - shoreSlope.x, 1,
            waveNormal.z / waveNormal.y - shoreSlope.y));
        crestHeight = clamp(crestHeight + shoreWave.height / max(_OceanCrestHeight, 0.01), -1, 1);
        oceanCoverage = max(oceanCoverage, saturate(shoreWave.surf * 0.8 * SurfFoam));
        swash = shoreWave.swash;
        shoreWaveWeight = shoreWave.weight;
        edgeHeight = (shoreWave.height * FlowWaveWeight(flow, input.regime.x) +
            shoreWave.runUp * LoogaSwashGridFade(grid)) * displacementCalm - input.vertexShoreHeight;
        // A noise of foam clumps raises and lowers the water a little at the edge, so the edge is ragged and
        // curved even where the ground has straight contours. The noise rides on the moving surface.
        [branch] if (shoreWave.edge > 0)
        {
            half breakup = SAMPLE_TEXTURE2D_LOD(_FoamDetailMap, sampler_FoamDetailMap,
                Rotate(grid, 0.83) / (_FoamDetailSize * 2), 1).r * 0.6 +
                SAMPLE_TEXTURE2D_LOD(_FoamDetailMap, sampler_FoamDetailMap,
                Rotate(grid, -0.41) / (_FoamDetailSize * 0.7), 0).r * 0.4;
            edgeHeight += (breakup - 0.5) * EdgeBreakupHeight * shoreWave.edge;
        }
        crestFoamHeight = -1;
        screenReflectionNormal = waveNormal;
    }
    else
    {
        float waveVariance;
        waveNormal = WaveNormal(grid, time, waveStrength, waveWeight, crestHeight, waveVariance,
            screenReflectionNormal);
        detailVariance += waveVariance;
        // Inland water has no foam on the wave crests: lake waves are too small to break, and the white crests
        // marched over the whole lake in one direction. Its foam comes from the shores, the contacts, the inflows
        // and the falls.
        crestFoamHeight = -1;
    }
    #else
    float waveVariance;
    waveNormal = WaveNormal(grid, time, waveStrength, waveWeight, crestHeight, waveVariance, screenReflectionNormal);
    detailVariance += waveVariance;
    crestFoamHeight = -1;
    #endif
    float2 waveSlope = waveNormal.xz / max(waveNormal.y, 0.2);
    // The waves that run out from the plunge of a fall tilt the surface and carry surf foam.
    // The size of a pixel on the water: its size across the view, stretched by the grazing angle.
    float pixelSize = 2 * distance / (UNITY_MATRIX_P._m11 * _ScreenParams.y) / max(abs(view.y), 0.2);
    PlungeWave plungeWave = PlungeWaveAt(grid, pixelSize);
    waveSlope -= plungeWave.slope * normalCalm;
    // Boils of fast water tilt the surface. Far away they fade, so they do not shimmer.
    waveSlope -= Turbulence(grid, flow, input.regime.x, time).yz *
        (1 - smoothstep(BoilFadeStart, BoilFadeEnd, distance)) * normalCalm;
    // Rushing water before a brink boils. Only the light follows the boils, so the weld line keeps its positions.
    [branch] if (rush > 0)
    {
        waveSlope -= LoogaBoils(grid, time).yz * (WeldRushBoils * rush) *
            (1 - smoothstep(BoilFadeStart, BoilFadeEnd, distance));
    }
    half3 normal = normalize(float3(waveSlope.x + slope.x, 1, waveSlope.y + slope.y));
    // Normal variance as GGX alpha^2: the detail that the pixel footprint averages away, and the optional normal AA
    // from the change of the normal across the pixel (screen-space derivatives). The ocean path has its own slope
    // variance.
    float3 normalDx = ddx(normal);
    float3 normalDy = ddy(normal);
    float normalVariance = oceanWaves ? 0 : min(2 * _NormalAA * (dot(normalDx, normalDx) + dot(normalDy, normalDy)),
        _NormalAALimit * _NormalAALimit) + detailVariance;
    // The ocean keeps its full normal for the Fresnel term, so the slopes facing the sky stay bright.
    half3 fresnelNormal = normalize(lerp(normal, waveNormal, oceanWaves ? 0 : FresnelNormalFlatten));

    BodyWaves w;
    w.normal = normal;
    w.screenReflectionNormal = screenReflectionNormal;
    w.waveNormal = waveNormal;
    w.fresnelNormal = fresnelNormal;
    w.normalDx = normalDx;
    w.normalDy = normalDy;
    w.normalVariance = normalVariance;
    w.oceanVariance = oceanVariance;
    w.crestHeight = crestHeight;
    w.crestFoamHeight = crestFoamHeight;
    w.oceanCoverage = oceanCoverage;
    w.swash = swash;
    w.shoreWaveWeight = shoreWaveWeight;
    w.edgeHeight = edgeHeight;
    w.plungeWave = plungeWave;
    w.phases = phases;
    return w;
}

// What lies behind the water surface at the pixel.
struct BodyDepth
{
    float2 screenUV;
    // Water thickness along the view in meters, and the refracted screen position of the scene behind.
    float thickness;
    float2 refractedUV;
    // Length of the light path through the water, and the water depth above the ground, in meters.
    float path;
    float waterDepth;
    // Water depth at the contact line straight behind the pixel, in meters.
    float contactDepth;
    // Change of the thickness and of the contact depth from one pixel to the next, in meters (see EdgeFilterPixels).
    float thicknessStep;
    float contactStep;
    // True past the water edge (the pixel is under the ground).
    bool cut;
};

// Change of the water thickness from one pixel to the next along one screen axis, in meters. surfaceStep is the change of
// the surface eye depth along this axis. Uses the side with the smaller change, so the outline of an object in the water
// does not count. A side with an object in front of the water does not count either.
float ThicknessAxisStep(int2 pixel, int2 axis, float surfaceEye, float surfaceStep, float thickness)
{
    float2 side = float2(
        LinearEyeDepth(WaterLoadSceneDepth(pixel - axis), _ZBufferParams) - (surfaceEye - surfaceStep),
        LinearEyeDepth(WaterLoadSceneDepth(pixel + axis), _ZBufferParams) - (surfaceEye + surfaceStep));
    // At a real shore the ground comes out of the water by about one surface step.
    bool2 inFront = side < -2 * abs(surfaceStep) - 0.01;
    float2 change = abs(side - thickness);
    if (all(inFront)) return 0;
    if (inFront.x) return change.y;
    if (inFront.y) return change.x;
    return min(change.x, change.y);
}

// Step 3: depth behind the surface and refraction.
BodyDepth GetBodyDepth(BodyInput input, BodyContext c, BodyWaves w)
{
    float3 positionWS = c.positionWS;
    float2 grid = c.grid;
    float time = c.time;
    half3 view = c.view;
    float distance = c.distance;
    float far = c.far;
    float2 flow = c.flow;
    float fast = c.fast;
    bool oceanWaves = c.oceanWaves;
    float slickMask = c.slickMask;
    float normalCalm = c.normalCalm;
    float displacementCalm = c.displacementCalm;
    float rush = c.rush;
    half3 normal = w.normal;
    half3 waveNormal = w.waveNormal;
    half3 fresnelNormal = w.fresnelNormal;
    float3 normalDx = w.normalDx;
    float3 normalDy = w.normalDy;
    float normalVariance = w.normalVariance;
    float oceanVariance = w.oceanVariance;
    float crestHeight = w.crestHeight;
    float crestFoamHeight = w.crestFoamHeight;
    half oceanCoverage = w.oceanCoverage;
    half swash = w.swash;
    half shoreWaveWeight = w.shoreWaveWeight;
    float edgeHeight = w.edgeHeight;
    PlungeWave plungeWave = w.plungeWave;
    FastPhases phases = w.phases;
    bool cut;

    // Depth behind the surface. Refraction moves the sample along the surface slope, but never onto an
    // object in front of the water.
    float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
    float surfaceEye = LinearEyeDepth(positionWS, GetWorldToViewMatrix());
    float rawDepth = WaterSceneDepth(screenUV);
    // The pixel water height moves the surface along the view ray, which changes the eye depth too.
    float edgeEye = surfaceEye - edgeHeight / max(view.y, 0.05) * surfaceEye / max(distance, 1e-3);
    float thickness = LinearEyeDepth(rawDepth, _ZBufferParams) - edgeEye;
    float2 refraction = (normal.xz - waveNormal.xz) * _RefractionStrength / max(surfaceEye, 0.5);
    refraction *= float2(UNITY_MATRIX_P._m00, UNITY_MATRIX_P._m11) * saturate(thickness);
    float2 refractedUV = screenUV + refraction;
    float refractedRaw = WaterSceneDepth(refractedUV);
    if (LinearEyeDepth(refractedRaw, _ZBufferParams) < surfaceEye)
    {
        refractedUV = screenUV;
        refractedRaw = rawDepth;
    }
    float3 sceneWS = ComputeWorldSpacePosition(refractedUV, refractedRaw, UNITY_MATRIX_I_VP);
    float path = min(length(sceneWS - positionWS), MaxPath);
    float waterDepth = max(positionWS.y + edgeHeight - sceneWS.y, 0);
    // The contact line uses the depth straight behind the pixel, so refraction does not move it.
    float contactHeight = positionWS.y + edgeHeight - ComputeWorldSpacePosition(screenUV, rawDepth,
        UNITY_MATRIX_I_VP).y;
    // Below the ground at the pixel water height: this is past the water edge.
    cut = edgeHeight != 0 && contactHeight < 0;
    float contactDepth = max(contactHeight, 0);
    contactDepth = min(contactDepth, max(thickness, 0));

    BodyDepth d;
    d.screenUV = screenUV;
    d.thickness = thickness;
    d.refractedUV = refractedUV;
    d.path = path;
    d.waterDepth = waterDepth;
    d.contactDepth = contactDepth;
    d.thicknessStep = max(abs(ddx(thickness)), abs(ddy(thickness)));
    float2 edgeEyeStep = float2(ddx(edgeEye), ddy(edgeEye));
    // The pixel derivatives also see leaves and other objects in front of the water, which would fade the water around
    // them. Only pixels that the step can fade need the exact value.
    [branch] if (thickness < EdgeFilterPixels * d.thicknessStep)
    {
        int2 pixel = int2(input.positionCS.xy);
        d.thicknessStep = max(ThicknessAxisStep(pixel, int2(1, 0), edgeEye, edgeEyeStep.x, thickness),
            ThicknessAxisStep(pixel, int2(0, 1), edgeEye, edgeEyeStep.y, thickness));
    }
    d.contactStep = max(abs(ddx(contactDepth)), abs(ddy(contactDepth)));
    d.cut = cut;
    return d;
}

// Foam of the pixel.
struct BodyFoam
{
    // Foam coverage (0 to 1) before the detail, and the foam detail texture sample.
    half coverage;
    half4 detail;
    // Final surface foam and the foam under the surface, 0 to 1.
    half foam;
    half subFoam;
    // 0 near, 1 where the foam detail becomes its average.
    half far;
    // Share of the foam with the Looga detail look (the rest has the flat ocean look).
    half detailLook;
};

// Step 4: foam coverage, foam detail and the foam under the surface.
BodyFoam GetBodyFoam(BodyInput input, BodyContext c, BodyWaves w, BodyDepth d)
{
    float3 positionWS = c.positionWS;
    float2 grid = c.grid;
    float time = c.time;
    half3 view = c.view;
    float distance = c.distance;
    float far = c.far;
    float2 flow = c.flow;
    float fast = c.fast;
    bool oceanWaves = c.oceanWaves;
    float slickMask = c.slickMask;
    float normalCalm = c.normalCalm;
    float displacementCalm = c.displacementCalm;
    float rush = c.rush;
    half3 normal = w.normal;
    half3 waveNormal = w.waveNormal;
    half3 fresnelNormal = w.fresnelNormal;
    float3 normalDx = w.normalDx;
    float3 normalDy = w.normalDy;
    float normalVariance = w.normalVariance;
    float oceanVariance = w.oceanVariance;
    float crestHeight = w.crestHeight;
    float crestFoamHeight = w.crestFoamHeight;
    half oceanCoverage = w.oceanCoverage;
    half swash = w.swash;
    half shoreWaveWeight = w.shoreWaveWeight;
    float edgeHeight = w.edgeHeight;
    PlungeWave plungeWave = w.plungeWave;
    FastPhases phases = w.phases;
    float2 screenUV = d.screenUV;
    float thickness = d.thickness;
    float2 refractedUV = d.refractedUV;
    float path = d.path;
    float waterDepth = d.waterDepth;
    float contactDepth = d.contactDepth;

    // Foam coverage and detail. The detail moves with the flow.
    float foamFast = saturate((length(flow) - _FastFoamStart) / max(_FastSpeed, 0.01));
    half whiteWater = max(input.regime.y * _RegimeWhiteWater, rush * WeldRushWhiteWater);
    // At the water edge the shore waves push the foam up and down the shore with each crest.
    half surge = oceanWaves ? lerp(saturate(0.5 + 0.5 * crestHeight), swash, shoreWaveWeight) : 0.5;
    half coverage = FoamCoverage(grid, oceanWaves ? positionWS.xz : grid, flow, time, contactDepth,
        waterDepth, crestFoamHeight, foamFast, whiteWater, surge, oceanWaves,
        min(distance * FoamSimBlur, FoamSimMaximumBlur), d.contactStep);
    coverage = max(coverage, plungeWave.foam);
    half4 foamDetail = 0;
    half foam = 0;
    half subFoam = 0;
    // Far away the detail becomes its average.
    half foamFar = smoothstep(0.2, 1, distance / max(FoamFadeDistance, 1));
    // Share of the foam with the Looga detail look, 0 to 1. The rest has the flat look of GodotOceanWaves, which
    // has no foam texture. The sea foam has the flat look, except in a current and in the rush before a brink.
    half detailLook = oceanWaves ? 0 : 1;
    [branch] if (coverage > 0.003 && oceanWaves)
    {
        // On the ocean the shore and contact foam rides the water surface, which moves up the shore with
        // the swash and back. A slow sea drift does not carry it away from the shore. In a current, such as
        // the outflow below a waterfall, the detail moves with the flow. The foam simulation gives that
        // foam its shape: patches that boil up at the impact and thin out downstream.
        foamDetail = FoamDetail(grid);
        half streak = smoothstep(FoamFlowStart, FoamFlowFull, length(flow));
        FlowPhases currentPhases = GetFlowPhases(flow, grid, time, CurrentFoamCycle);
        [branch] if (streak > 0.01)
        {
            foamDetail = lerp(foamDetail, CurrentFoamDetail(grid, currentPhases), streak);
        }
        detailLook = max(streak, saturate(rush));
        // The flat foam is the coverage itself. The detail texture is rank-equalized, so its mean is the coverage.
        foam = lerp(coverage, lerp(FoamFromDetail(foamDetail, coverage), coverage * 0.6, foamFar), detailLook);
        float2 subGrid = grid - view.xz / max(view.y, 0.25) * SubFoamDepth;
        half subDetail = SAMPLE_TEXTURE2D_BIAS(_FoamDetailMap, sampler_FoamDetailMap,
            Rotate(subGrid, 1.21) / (_FoamDetailSize * 1.7), 2).r;
        // In a current the foam under the surface moves with the flow too.
        [branch] if (streak > 0.01)
        {
            half flowing = SAMPLE_TEXTURE2D_BIAS(_FoamDetailMap, sampler_FoamDetailMap,
                Rotate(subGrid - currentPhases.offset0, 1.21) / (_FoamDetailSize * 1.7), 2).r *
                currentPhases.weight0 + SAMPLE_TEXTURE2D_BIAS(_FoamDetailMap, sampler_FoamDetailMap,
                Rotate(subGrid - currentPhases.offset1, 1.21) / (_FoamDetailSize * 1.7), 2).r *
                currentPhases.weight1;
            subDetail = lerp(subDetail, flowing, streak);
        }
        // GodotOceanWaves has no foam under the surface. Only foam with the detail look keeps it.
        subFoam = saturate((subDetail - 1 + coverage * 1.2) / 0.5) * coverage * _SubFoam * detailLook;
    }
    else if (coverage > 0.003)
    {
        // In a current the foam detail is the current foam of the ocean path: hex tiles without a repeat and one
        // flow cycle of fixed length. The detail of slow water shortened its cycle in fast water, so the foam
        // pulsed, and its plain tiles repeated in rows over the wide foam below a fall.
        half streak = smoothstep(FoamFlowStart, FoamFlowFull, length(flow));
        FlowPhases currentPhases = GetFlowPhases(flow, grid, time, CurrentFoamCycle);
        [branch] if (streak < 0.99)
        {
            foamDetail = FoamDetail(grid - phases.slow.offset0) * phases.slow.weight0 +
                FoamDetail(grid - phases.slow.offset1) * phases.slow.weight1;
            [branch] if (phases.blend > 0.01)
            {
                half4 fastDetail = FoamDetail(grid - phases.fast.offset0) * phases.fast.weight0 +
                    FoamDetail(grid - phases.fast.offset1) * phases.fast.weight1;
                foamDetail = lerp(foamDetail, fastDetail, phases.blend);
            }
        }
        [branch] if (streak > 0.01)
        {
            foamDetail = lerp(foamDetail, CurrentFoamDetail(grid, currentPhases), streak);
        }
        // Far away the foam is about its average share of the coverage.
        foam = lerp(FoamFromDetail(foamDetail, coverage), coverage * 0.6, foamFar);
        // Foam under the surface: the same coverage seen lower along the view, soft and wider. In a current it
        // moves with the two current phases, so it does not jump back at the end of a cycle.
        float2 subGrid = grid - view.xz / max(view.y, 0.25) * SubFoamDepth;
        half subDetail = SAMPLE_TEXTURE2D_BIAS(_FoamDetailMap, sampler_FoamDetailMap,
            Rotate(subGrid - phases.slow.offset0, 1.21) / (_FoamDetailSize * 1.7), 2).r;
        [branch] if (streak > 0.01)
        {
            half flowing = SAMPLE_TEXTURE2D_BIAS(_FoamDetailMap, sampler_FoamDetailMap,
                Rotate(subGrid - currentPhases.offset0, 1.21) / (_FoamDetailSize * 1.7), 2).r *
                currentPhases.weight0 + SAMPLE_TEXTURE2D_BIAS(_FoamDetailMap, sampler_FoamDetailMap,
                Rotate(subGrid - currentPhases.offset1, 1.21) / (_FoamDetailSize * 1.7), 2).r *
                currentPhases.weight1;
            subDetail = lerp(subDetail, flowing, streak);
        }
        subFoam = saturate((subDetail - 1 + coverage * 1.2) / 0.5) * coverage * _SubFoam;
    }
    #if defined(_OCEAN_WAVES)
    // Whitecaps as GodotOceanWaves draws them: the coverage from the cascade foam is the foam, with no texture.
    foam = max(foam, saturate(oceanCoverage));
    #endif
    // Rushing water before a brink is milky all through, near as far. Its white water is thin, so near the camera
    // the detail showed only a few bubbles, and the band was lighter only far away, where the foam is its average.
    // Near the camera that average is the least foam. The bubbles vary it.
    half rushFoam = min(coverage, rush * WeldRushWhiteWater * 1.2) * 0.6 * lerp(0.7, 1.3, foamDetail.g);
    foam = max(foam, lerp(rushFoam, 0, foamFar));

    BodyFoam f;
    f.coverage = coverage;
    f.detail = foamDetail;
    f.foam = foam;
    f.subFoam = subFoam;
    f.far = foamFar;
    f.detailLook = detailLook;
    return f;
}

// Color (without fog) and alpha of the body surface. cut = the pixel is past the water edge.
// Steps 1-4 gather the surface; step 5 (below) lights it: water light (WaterLight), then the lit foam on top.
half3 ShadeBody(BodyInput input, out half alpha, out bool cut)
{
    BodyContext c = GetBodyContext(input);
    BodyWaves w = GetBodyWaves(input, c);
    BodyDepth d = GetBodyDepth(input, c, w);
    BodyFoam f = GetBodyFoam(input, c, w, d);
    cut = d.cut;

    // Step 5: light.
    float3 positionWS = c.positionWS;
    float2 grid = c.grid;
    float time = c.time;
    half3 view = c.view;
    float distance = c.distance;
    float far = c.far;
    float2 flow = c.flow;
    float fast = c.fast;
    bool oceanWaves = c.oceanWaves;
    float slickMask = c.slickMask;
    float normalCalm = c.normalCalm;
    float displacementCalm = c.displacementCalm;
    float rush = c.rush;
    half3 normal = w.normal;
    half3 waveNormal = w.waveNormal;
    half3 fresnelNormal = w.fresnelNormal;
    float3 normalDx = w.normalDx;
    float3 normalDy = w.normalDy;
    float normalVariance = w.normalVariance;
    float oceanVariance = w.oceanVariance;
    float crestHeight = w.crestHeight;
    float crestFoamHeight = w.crestFoamHeight;
    half oceanCoverage = w.oceanCoverage;
    half swash = w.swash;
    half shoreWaveWeight = w.shoreWaveWeight;
    float edgeHeight = w.edgeHeight;
    PlungeWave plungeWave = w.plungeWave;
    FastPhases phases = w.phases;
    float2 screenUV = d.screenUV;
    float thickness = d.thickness;
    float2 refractedUV = d.refractedUV;
    float path = d.path;
    float waterDepth = d.waterDepth;
    float contactDepth = d.contactDepth;
    half coverage = f.coverage;
    half4 foamDetail = f.detail;
    half foam = f.foam;
    half subFoam = f.subFoam;
    half foamFar = f.far;
    half detailLook = f.detailLook;

    // On a fall sheet the flat-surface normals turn with the sheet.
    half3 litNormal = normal;
    half3 litFresnelNormal = fresnelNormal;
    #if defined(_WATER_FALL)
    litNormal = RotateFromUp(normal, input.up);
    litFresnelNormal = RotateFromUp(fresnelNormal, input.up);
    #endif

    // Light.
    float4 shadowCoord = TransformWorldToShadowCoord(positionWS);
    Light light = GetMainLight(shadowCoord);
    #if defined(_LOOGA_TRANSPARENT_SHADOW_PAGES) || defined(_LOOGA_TRANSPARENT_SHADOW_RAYS)
    // With Looga Shadows pages, the static casters are in the pages, not in the atlas. With rays, there is no atlas.
    light.shadowAttenuation = LoogaSurfaceMainLightShadow(positionWS, screenUV);
    #endif
    half3 sun = light.color * (light.shadowAttenuation * light.distanceAttenuation);
    half3 ambient = SampleSH(litNormal);
    half godotFresnel = GodotFresnel(litFresnelNormal, view);

    WaterLightInput lightInput;
    lightInput.positionWS = positionWS;
    lightInput.screenUV = screenUV;
    lightInput.view = view;
    lightInput.normal = litNormal;
    lightInput.fresnelNormal = litFresnelNormal;
    lightInput.refractedUV = refractedUV;
    lightInput.path = path;
    // The bubbles of rushing water before a brink hide the ground under it and the drop past it.
    lightInput.cloud = saturate(rush * WeldRushCloud);
    lightInput.crestLight = saturate(crestHeight * 0.5 + 0.5);
    lightInput.subFoam = subFoam;
    // Light from the surface.
    float perceptualRoughness = 1 - lerp(_Smoothness, FarSmoothness, far);
    // The lost slope variance (ocean, detail and waves) widens the GGX lobe: alpha^2 = alpha0^2 + variance (Beckmann m^2 = 2 sigma^2 per
    // axis, and the variance is the sum of both axes).
    float ggxAlpha = perceptualRoughness * perceptualRoughness;
    perceptualRoughness = sqrt(min(1, sqrt(ggxAlpha * ggxAlpha + _OceanSlopeVariance * oceanVariance +
        normalVariance)));
    // Foam breaks up the reflection. Between the bubbles the water is rough and tilts in all directions,
    // so the mirror image there is blurred and distorted, and dense foam hides it.
    half foamArea = saturate(max(coverage, oceanCoverage)) * (1 - foamFar * 0.5);
    // GodotOceanWaves adds (1 - Fresnel) x foam to the roughness and keeps the reflection under the foam.
    lightInput.perceptualRoughness = lerp(min(1, perceptualRoughness + (1 - godotFresnel) * foam),
        lerp(perceptualRoughness, 0.5, foamArea), detailLook);
    half2 foamTilt = (foamDetail.rg - 0.5) * (foamArea * 0.6 * detailLook);
    half3 reflectionNormal = normalize(half3(normal.x + foamTilt.x, normal.y, normal.z + foamTilt.y));
    #if defined(_WATER_FALL)
    reflectionNormal = RotateFromUp(reflectionNormal, input.up);
    #endif
    lightInput.reflectionNormal = reflectionNormal;
    // The screen-space reflection follows only the wave normal (the wind waves, or the ocean waves). Every texture
    // ripple layer has features smaller than a pixel far away, and their flow moved the lookup to other points of the
    // scene in each frame, which flickered. The analytic waves are smooth and fade where the pixels do not resolve
    // them. The ripples still shape the sun highlight, the probe reflection and the roughness.
    half3 screenReflectionNormal = w.screenReflectionNormal;
    #if defined(_WATER_FALL)
    screenReflectionNormal = RotateFromUp(screenReflectionNormal, input.up);
    #endif
    lightInput.screenReflectionNormal = screenReflectionNormal;
    lightInput.screenReflection = 1;
    lightInput.foamArea = foamArea;
    lightInput.foam = foam;
    // Foam is matte: dense foam covers the reflection and the sun highlight of the water below it.
    lightInput.gloss = lerp(1, 1 - saturate(foam * 1.5), detailLook);
    #if defined(_WATER_FALL)
    // On a sheet the planar mirror fades out smoothly as the water drops below the reflection plane.
    float planarOffset = abs(input.surfaceHeight - _LoogaPlanarReflectionParams.x);
    lightInput.planar = _LoogaPlanarReflectionParams.y *
        saturate(1 - (planarOffset - PlanarHeightTolerance) / PlanarHeightTolerance);
    #else
    lightInput.planar = abs(input.surfaceHeight - _LoogaPlanarReflectionParams.x) < PlanarHeightTolerance ?
        _LoogaPlanarReflectionParams.y : 0;
    #endif
    half3 color = WaterLight(lightInput, light, sun);

    // Surface foam: rough and diffuse, so it covers the reflection and the sun highlight. The light wraps
    // around the bubbles, the low parts between them are darker, and thin foam lets the sun through.
    half foamOcclusion = lerp(1 - FoamOcclusion, 1, foamDetail.a);
    half wrap = saturate((dot(litNormal, light.direction) + 0.5) / 1.5);
    half backLight = pow(saturate(dot(view, -light.direction)), 4) * (1 - foam) * FoamTranslucency;
    half3 foamLit = _FoamColor.rgb * ((ambient + sun * wrap) * foamOcclusion + sun * backLight);
    half3 detailColor = lerp(color, foamLit, foam);
    // GodotOceanWaves foam: the albedo and the diffuse light both mix to the foam colour, so thin foam is faint.
    // Its diffuse foam light has no N dot L term and is scaled by 1 - Fresnel.
    half3 flatColor = color * (1 - foam) +
        _FoamColor.rgb * foam * (ambient + sun * ((1 - godotFresnel) * foam) * _FoamColor.rgb);
    color = lerp(flatColor, detailColor, detailLook);

    // Foam floats on top, so it stays visible where the thin water at the edge fades out.
    // On a gentle beach a few centimeters of water are a meter of sand, so the foam fades only over the last
    // 2.5 cm and reaches the water edge.
    // Far away the fade spreads over a few pixels (EdgeFilterPixels), so the edge does not flicker.
    float edgeStep = EdgeFilterPixels * d.thicknessStep;
    alpha = max(saturate(thickness / max(_EdgeFade, edgeStep)), foam * saturate(thickness / max(0.025, edgeStep))) *
        saturate(input.flowAlpha);
    return color;
}

#endif
