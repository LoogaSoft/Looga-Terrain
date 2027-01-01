#ifndef LOOGA_TERRAIN_SURFACE_RELIEF_INCLUDED
#define LOOGA_TERRAIN_SURFACE_RELIEF_INCLUDED

// Real bumps in the ground near the camera (TerrainGroundRelief.cs). The hull shader splits the triangles of the selected
// patches to a fixed size on the screen, and the domain shader lifts the new vertices by the texture height of the
// strongest layer, with the same rules as the parallax (LoogaParallaxOffset). Everything that two triangles share comes
// from the shared edge or the world position only, so there are no cracks. At the tile edges the bumps end, because the
// control maps of two tiles can differ there.

// x smallest triangle edge in meters, y edge in meters for each meter of distance.
float4 _LoogaReliefShape;
// The meters along a tile edge where the bumps end.
#define LOOGA_RELIEF_TILE_EDGE 0.5
// The depth passes draw the flat ground first. The split triangles are this much higher (meters), or rounding puts parts of
// them behind that depth. The lift ends between these distances past the bumps, where no triangle is split
// (TerrainGroundRelief.Margin).
#define LOOGA_RELIEF_LIFT 0.004
#define LOOGA_RELIEF_LIFT_START 2.0
#define LOOGA_RELIEF_LIFT_END 4.0

struct LoogaReliefPoint
{
    float3 positionWS : INTERNALTESSPOS;
    float2 uv : TEXCOORD0;
};

struct LoogaReliefFactors
{
    float edges[3] : SV_TessFactor;
    float inside : SV_InsideTessFactor;
};

LoogaReliefPoint LoogaReliefVertex(LoogaTerrainAttributes input)
{
    LoogaReliefPoint output;
    float3 normalWS;
    GetLoogaTerrainVertex(input, output.positionWS, normalWS, output.uv);
    return output;
}

float LoogaReliefEdgeSize(float3 positionWS)
{
    return max(_LoogaReliefShape.x, distance(positionWS, GetCameraPositionWS()) * _LoogaReliefShape.y);
}

float LoogaReliefEdgeFactor(float3 a, float3 b)
{
    float3 middle = (a + b) * 0.5;
    float size = distance(a, b);
    bool isNear = distance(middle, GetCameraPositionWS()) - size * 0.5 < _LoogaRelief.z;
    return isNear ? clamp(size / LoogaReliefEdgeSize(middle), 1.0, 64.0) : 1.0;
}

// True when the three points, with the height of the bumps around them, are outside one side of the view.
bool LoogaReliefOutsideView(float3 a, float3 b, float3 c)
{
    float4 clipA = TransformWorldToHClip(a);
    float4 clipB = TransformWorldToHClip(b);
    float4 clipC = TransformWorldToHClip(c);
    float margin = 2.0 * _LoogaRelief.x * max(abs(UNITY_MATRIX_P._m00), abs(UNITY_MATRIX_P._m11)) + _LoogaRelief.x;
    float3 w = float3(clipA.w, clipB.w, clipC.w) + margin;
    float3 x = float3(clipA.x, clipB.x, clipC.x);
    float3 y = float3(clipA.y, clipB.y, clipC.y);
    return all(x > w) || all(x < -w) || all(y > w) || all(y < -w) || all(w < 0.0);
}

LoogaReliefFactors LoogaReliefPatch(InputPatch<LoogaReliefPoint, 3> patch)
{
    LoogaReliefFactors output;
    float3 a = patch[0].positionWS;
    float3 b = patch[1].positionWS;
    float3 c = patch[2].positionWS;
    if (LoogaReliefOutsideView(a, b, c))
    {
        output.edges[0] = output.edges[1] = output.edges[2] = output.inside = 0.0;
    }
    else
    {
        // Edge i is opposite to point i.
        output.edges[0] = LoogaReliefEdgeFactor(b, c);
        output.edges[1] = LoogaReliefEdgeFactor(c, a);
        output.edges[2] = LoogaReliefEdgeFactor(a, b);
        output.inside = (output.edges[0] + output.edges[1] + output.edges[2]) / 3.0;
    }
    return output;
}

[domain("tri")]
[partitioning("fractional_odd")]
[outputtopology("triangle_cw")]
[outputcontrolpoints(3)]
[patchconstantfunc("LoogaReliefPatch")]
[maxtessfactor(64.0)]
LoogaReliefPoint LoogaReliefHull(InputPatch<LoogaReliefPoint, 3> patch, uint id : SV_OutputControlPointID)
{
    return patch[id];
}

// The height of the bumps over the terrain surface, in meters.
float LoogaReliefOffset(float3 positionWS, float2 uv)
{
    float2 tileEdge = min(uv, 1.0 - uv) * _LoogaSize.xz;
    float fade = LoogaReliefFade(positionWS) * smoothstep(0.0, LOOGA_RELIEF_TILE_EDGE, min(tileEdge.x, tileEdge.y));
    float past = distance(positionWS, GetCameraPositionWS()) - _LoogaRelief.z;
    float offset = LOOGA_RELIEF_LIFT * (1.0 - smoothstep(LOOGA_RELIEF_LIFT_START, LOOGA_RELIEF_LIFT_END, past));
    UNITY_BRANCH
    if (fade > 0.0)
    {
        // The vertex distance is the texture footprint, so the heights hold no detail that the vertices cannot show.
        float size = LoogaReliefEdgeSize(positionWS);
        uint sampleCount = 0;
        LoogaLayerSelection selection = ReadLoogaControlMaps(uv, float2(size / _LoogaSize.x, 0.0),
            float2(0.0, size / _LoogaSize.z), positionWS.xz, sampleCount);
        int layer = selection.indices.x;
        LoogaTriplanar triplanar = PrepareLoogaTriplanar(positionWS, float3(size, 0.0, 0.0), float3(0.0, 0.0, size),
            LoogaNormal(uv));
        float amount = LoogaReliefLayer(layer) * _LoogaRelief.x * fade * triplanar.weights.y
            * LoadLoogaLayer(layer, LOOGA_LAYER_ROW_HEIGHT).w * saturate((selection.weights.x - selection.weights.y) * 4.0);
        UNITY_BRANCH
        if (amount > 0.0)
        {
            LoogaLayerSetup setup = GetLoogaLayerSetup(layer, 0);
            LoogaProjection uvs = GetLoogaLayerProjection(triplanar, 1, setup.uvRow, setup.rotation);
            float2 uv0 = uvs.uv;
            float2 uv1 = uvs.uv;
            float2 uv2 = uvs.uv;
            half3 weights = half3(1, 0, 0);
            UNITY_BRANCH
            if (setup.stochastic)
            {
                PrepareLoogaStochastic(uvs.uv, uv0, uv1, uv2, weights);
                weights /= max(weights.x + weights.y + weights.z, 1e-4h);
            }
            float height = SampleLoogaParallaxHeight(layer, uvs.uv, uvs, uv0 - uvs.uv, uv1 - uvs.uv, uv2 - uvs.uv, weights,
                setup.stochastic, sampleCount);
            offset += amount * height;
        }
    }
    return offset;
}

[domain("tri")]
LoogaTerrainVaryings LoogaReliefDomain(LoogaReliefFactors factors, const OutputPatch<LoogaReliefPoint, 3> patch,
    float3 weights : SV_DomainLocation)
{
    LoogaTerrainVaryings output = (LoogaTerrainVaryings)0;
    UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
    float3 positionWS = patch[0].positionWS * weights.x + patch[1].positionWS * weights.y + patch[2].positionWS * weights.z;
    float2 uv = patch[0].uv * weights.x + patch[1].uv * weights.y + patch[2].uv * weights.z;
    positionWS.y += LoogaReliefOffset(positionWS, uv);

    output.positionCS = TransformWorldToHClip(positionWS);
    output.positionWS = positionWS;
    output.positionRWS = positionWS - GetCameraPositionWS();
    output.normalWS = LoogaNormal(uv);
    output.uv = uv;
    OUTPUT_LIGHTMAP_UV(uv, unity_LightmapST, output.staticLightmapUV);
    #if defined(DYNAMICLIGHTMAP_ON)
        output.dynamicLightmapUV = uv * unity_DynamicLightmapST.xy + unity_DynamicLightmapST.zw;
    #endif
    OUTPUT_SH4(positionWS, output.normalWS, GetWorldSpaceNormalizeViewDir(positionWS), output.vertexSH,
        output.probeOcclusion);
    return output;
}

#endif
