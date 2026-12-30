#ifndef LOOGA_ROAD_VG_MASKED_INCLUDED
#define LOOGA_ROAD_VG_MASKED_INCLUDED

// The virtual geometry rasters of the Looga road shader (LoogaVgVisibility.hlsl). The road always takes the masked
// rasters: they move the slab lip toward the camera (RoadLipPosition) and cut the gaps of the broken edge, as the mesh
// passes do. Define LOOGA_ROAD_VG_SHADOW for the shadow caster pass, and also LOOGA_ROAD_VG_SHADOW_PAGES for the shadow
// page pass (include LoogaShadowPageWrite.hlsl first). The shadow passes draw the whole slab, as the mesh pass does.
#include "Packages/com.loogasoft.loogaterrain/Runtime/Roads/Shaders/LoogaRoadSurface.hlsl"

struct RoadMaskedVaryings
{
    float4 positionCS : SV_POSITION;
#if !defined(LOOGA_ROAD_VG_SHADOW)
    nointerpolation uint id : TEXCOORD0;
    float3 positionWS : TEXCOORD1;
    float3 positionRWS : TEXCOORD2;
    float4 road : TEXCOORD3;
    half2 joins : TEXCOORD4;
#endif
};

RoadMaskedVaryings RoadMaskedVertex(uint vertexId : SV_VertexID, uint instanceId : SV_InstanceID)
{
    RoadMaskedVaryings output;
#if defined(LOOGA_ROAD_VG_SHADOW)
#if defined(LOOGA_ROAD_VG_SHADOW_PAGES)
    LoogaPageWriteSetLevel((uint)_LoogaPageWriteLevel);
#endif
    output.positionCS = VgLoadMaskedShadowCorner(vertexId, instanceId).positionCS;
#else
    VgMaskedCorner c = VgLoadMaskedCorner(vertexId, instanceId);
    output.joins = (half2)VgMaskedVertexInput(c, VG_CHANNEL_COLOR).rg;
    output.positionCS = TransformWorldToHClip(RoadLipPosition(c.positionWS, output.joins.g));
    output.id = c.id;
    output.positionWS = c.positionWS;
    output.positionRWS = c.positionWS - GetCameraPositionWS();
    output.road = VgMaskedVertexInput(c, VG_CHANNEL_UV1);
#endif
    return output;
}

#if defined(LOOGA_ROAD_VG_SHADOW_PAGES)
half4 RoadMaskedFragment(RoadMaskedVaryings input) : SV_Target
{
    LoogaPageWriteSetLevel((uint)_LoogaPageWriteLevel);
    LoogaShadowPageWrite(input.positionCS, LoogaShadowPageWriteBias(input.positionCS.z));
    return 0;
}
#elif defined(LOOGA_ROAD_VG_SHADOW)
half4 RoadMaskedFragment(RoadMaskedVaryings input) : SV_Target
{
    return 0;
}
#else
uint2 RoadMaskedFragment(RoadMaskedVaryings input) : SV_Target
{
#if defined(_ROAD_WEAR) && defined(_BROKEN_EDGE)
    float4 footprint = float4(ddx(input.positionRWS.xz), ddy(input.positionRWS.xz));
    clip(RoadEvaluateEdge(input.road, input.joins, input.positionWS.xz, input.positionRWS, footprint).inside);
#endif
    return VgMaskedVisibilityOutput(input.id, input.positionCS);
}
#endif

#endif
