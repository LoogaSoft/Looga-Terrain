#ifndef LOOGA_TERRAIN_SURFACE_DISPLACEMENT_INCLUDED
#define LOOGA_TERRAIN_SURFACE_DISPLACEMENT_INCLUDED

// Displacement of the ground near the camera (TerrainDisplacement.cs). The hull shader splits the triangles of the selected
// patches to a fixed size on the screen, and the domain shader moves the new vertices by the texture height (albedo alpha).
// The average height of a texture stays on the terrain surface, so plants, objects and physics fit to it.
// Everything that two triangles share comes from the shared edge or the world position only, so there are no gaps. All
// passes run this code with precise positions, so the depth of two passes is the same.

struct LoogaDisplacementPoint
{
    float3 positionWS : INTERNALTESSPOS;
    float2 uv : TEXCOORD0;
};

struct LoogaDisplacementFactors
{
    float edges[3] : SV_TessFactor;
    float inside : SV_InsideTessFactor;
};

LoogaDisplacementPoint LoogaDisplacementVertex(LoogaTerrainAttributes input)
{
    precise LoogaDisplacementPoint output;
    float3 normalWS;
    GetLoogaTerrainVertex(input, output.positionWS, normalWS, output.uv);
    return output;
}

// The part of an edge along the view that does not count, squared. The eye sees such an edge shorter. The rest keeps the
// shape of bumps that stand in a row.
#define LOOGA_DISPLACEMENT_VIEW_CUT 0.9

float LoogaDisplacementEdgeSize(float3 positionWS)
{
    return max(_LoogaDisplacementView.y, distance(positionWS, GetCameraPositionWS()) * _LoogaDisplacementView.z);
}

float LoogaDisplacementEdgeFactor(float3 a, float3 b)
{
    float3 middle = (a + b) * 0.5;
    float3 edge = b - a;
    float3 view = middle - GetCameraPositionWS();
    float viewDistance = max(length(view), 0.001);
    float along = dot(edge, view) / viewDistance;
    float size = sqrt(max(dot(edge, edge) - along * along * LOOGA_DISPLACEMENT_VIEW_CUT, 0.0));
    bool isNear = viewDistance - length(edge) * 0.5 < _LoogaDisplacement.z;
    return isNear ? clamp(size / LoogaDisplacementEdgeSize(middle), 1.0, 64.0) : 1.0;
}

// True when the three points, with the height of the bumps around them, are outside one side of the view.
bool LoogaDisplacementOutsideView(float3 a, float3 b, float3 c)
{
    float4 clipA = TransformWorldToHClip(a);
    float4 clipB = TransformWorldToHClip(b);
    float4 clipC = TransformWorldToHClip(c);
    float height = _LoogaDisplacement.w;
    float margin = 2.0 * height * max(abs(UNITY_MATRIX_P._m00), abs(UNITY_MATRIX_P._m11)) + height;
    float3 w = float3(clipA.w, clipB.w, clipC.w) + margin;
    float3 x = float3(clipA.x, clipB.x, clipC.x);
    float3 y = float3(clipA.y, clipB.y, clipC.y);
    return all(x > w) || all(x < -w) || all(y > w) || all(y < -w) || all(w < 0.0);
}

LoogaDisplacementFactors LoogaDisplacementPatch(InputPatch<LoogaDisplacementPoint, 3> patch)
{
    precise LoogaDisplacementFactors output;
    float3 a = patch[0].positionWS;
    float3 b = patch[1].positionWS;
    float3 c = patch[2].positionWS;
    if (LoogaDisplacementOutsideView(a, b, c))
    {
        output.edges[0] = output.edges[1] = output.edges[2] = output.inside = 0.0;
    }
    else
    {
        // Edge i is opposite to point i.
        output.edges[0] = LoogaDisplacementEdgeFactor(b, c);
        output.edges[1] = LoogaDisplacementEdgeFactor(c, a);
        output.edges[2] = LoogaDisplacementEdgeFactor(a, b);
        output.inside = (output.edges[0] + output.edges[1] + output.edges[2]) / 3.0;
    }
    return output;
}

[domain("tri")]
[partitioning("fractional_odd")]
[outputtopology("triangle_cw")]
[outputcontrolpoints(3)]
[patchconstantfunc("LoogaDisplacementPatch")]
[maxtessfactor(64.0)]
LoogaDisplacementPoint LoogaDisplacementHull(InputPatch<LoogaDisplacementPoint, 3> patch, uint id : SV_OutputControlPointID)
{
    return patch[id];
}

// The height of a layer over its average, in meters.
float LoogaLayerDisplacement(int layer, LoogaTriplanar triplanar)
{
    float displacement = 0.0;
    float scale = LoadLoogaLayer(layer, LOOGA_LAYER_ROW_HEIGHT).w;
    UNITY_BRANCH
    if (scale > 0.0)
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
        uint sampleCount = 0;
        float height = SampleLoogaParallaxHeight(layer, uvs.uv, uvs, uv0 - uvs.uv, uv1 - uvs.uv, uv2 - uvs.uv, weights,
            setup.stochastic, sampleCount);
        // The last mip level holds one value, the average.
        float average = SAMPLE_TEXTURE2D_ARRAY_LOD(_LoogaAlbedoArray, sampler_LoogaAlbedoArray, float2(0.5, 0.5), layer, 16.0).a;
        displacement = scale * (height - average);
    }
    return displacement * _LoogaDisplacement.x;
}

// The height of the displaced ground over the terrain surface, in meters.
float LoogaDisplacementOffset(float3 positionWS, float2 uv)
{
    float offset = 0.0;
    float share = LoogaDisplacementShare(positionWS, uv);
    UNITY_BRANCH
    if (share > 0.0)
    {
        // The vertex distance is the texture footprint, so the heights hold no detail that the vertices cannot show. It is
        // longer along the view, as in the edge factor.
        float size = LoogaDisplacementEdgeSize(positionWS);
        float3 view = normalize(positionWS - GetCameraPositionWS());
        float flat = length(view.xz);
        float2 along = flat > 0.001 ? view.xz / flat : float2(1.0, 0.0);
        float3 dx = float3(-along.y, 0.0, along.x) * size;
        float3 dy = float3(along.x, 0.0, along.y) * (size / sqrt(1.0 - flat * flat * LOOGA_DISPLACEMENT_VIEW_CUT));
        uint sampleCount = 0;
        LoogaLayerSelection selection = ReadLoogaControlMaps(uv, dx.xz / _LoogaTerrainSize.xy, dy.xz / _LoogaTerrainSize.xy,
            positionWS.xz, sampleCount);
        LoogaTriplanar triplanar = PrepareLoogaTriplanar(positionWS, dx, dy, LoogaNormal(uv));
        // The two strongest layers mix by their weight over the third layer. A change of the order then makes no step.
        float2 weights = max(selection.weights.xy - selection.weights.z, 0.0);
        offset = weights.x * LoogaLayerDisplacement(selection.indices.x, triplanar);
        UNITY_BRANCH
        if (weights.y > 0.0) offset += weights.y * LoogaLayerDisplacement(selection.indices.y, triplanar);
        offset *= share * triplanar.weights.y / max(weights.x + weights.y, 0.25);
    }
    return offset;
}

[domain("tri")]
#if defined(LOOGA_TERRAIN_DEPTH_PASS)
LoogaTerrainDepthVaryings LoogaDisplacementDomain(
#else
LoogaTerrainVaryings LoogaDisplacementDomain(
#endif
    LoogaDisplacementFactors factors, const OutputPatch<LoogaDisplacementPoint, 3> patch, float3 weights : SV_DomainLocation)
{
    precise float2 uv = patch[0].uv * weights.x + patch[1].uv * weights.y + patch[2].uv * weights.z;
    precise float3 positionWS = patch[0].positionWS * weights.x + patch[1].positionWS * weights.y
        + patch[2].positionWS * weights.z;
    positionWS.y += LoogaDisplacementOffset(positionWS, uv);
    precise float4 positionCS = TransformWorldToHClip(positionWS);
    #if defined(LOOGA_TERRAIN_DEPTH_PASS)
        LoogaTerrainDepthVaryings output = (LoogaTerrainDepthVaryings)0;
        UNITY_INITIALIZE_VERTEX_OUTPUT_STEREO(output);
        output.positionCS = positionCS;
        output.uv = uv;
        output.normalWS = LoogaNormal(uv);
        return output;
    #else
        return GetLoogaTerrainVaryings(positionCS, positionWS, LoogaNormal(uv), uv);
    #endif
}

#endif
