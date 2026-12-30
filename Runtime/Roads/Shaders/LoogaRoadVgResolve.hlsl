#ifndef LOOGA_ROAD_VG_RESOLVE_INCLUDED
#define LOOGA_ROAD_VG_RESOLVE_INCLUDED

// Virtual geometry material of the Looga road shader (contract: LoogaVgResolve.hlsl). For each pixel of a virtual
// geometry instance, it rebuilds the values that RoadVertex and the interpolation give a mesh pixel, with their pixel
// steps, and runs the G-buffer function of the mesh pass. The raster has already cut the gaps of the broken edge and
// moved the lip (LoogaRoadVgMasked.hlsl). A project shader includes its ground hook before this file.
#define LOOGA_ROAD_VG_RESOLVE 1
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.loogasoft.loogagraphicspro/VirtualGeometry/Rendering/ShaderLibrary/LoogaVgResolve.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Roads/Shaders/LoogaRoadGBuffer.hlsl"

// Selects the vertex channels of the road. Call it before VgLoadResolvePixel.
void RoadVgSelectChannels()
{
    VgResolveChannels = VG_CHANNEL_BIT(VG_CHANNEL_NORMAL) | VG_CHANNEL_BIT(VG_CHANNEL_COLOR) |
        VG_CHANNEL_BIT(VG_CHANNEL_UV1);
}

// The G-buffer values of a loaded pixel. The compute form (LoogaRoadVgShade.compute) runs it too.
LoogaGBufferOutput RoadVgShade(VgResolvePixel p, float2 pixel)
{
    VgAttribute road = VgResolveInput(p, VG_CHANNEL_UV1);
    VgAttribute joins = VgResolveInput(p, VG_CHANNEL_COLOR);
    RoadVgSteps.positionDx = p.positionDx;
    RoadVgSteps.positionDy = p.positionDy;
    RoadVgSteps.roadDx = road.dx;
    RoadVgSteps.roadDy = road.dy;
    RoadVgSteps.joinsDx = (half2)joins.dx.rg;
    RoadVgSteps.joinsDy = (half2)joins.dy.rg;

    Varyings input = (Varyings)0;
    input.positionCS = float4(pixel, p.depth, 1.0);
    input.positionWS = p.positionWS;
    input.positionRWS = p.positionWS - GetCameraPositionWS();
    input.normalWS = (half3)VgResolveNormalWS(p);
    // Virtual geometry has no tangents. The slab UVs follow world X and Z, so the tangent is world X on the surface.
    input.tangentWS = half4(normalize(half3(1.0h, 0.0h, 0.0h) - input.normalWS * input.normalWS.x), -1.0h);
    input.road = road.value;
    input.joins = (half2)joins.value.rg;
    OUTPUT_SH4(p.positionWS, input.normalWS.xyz, GetWorldSpaceNormalizeViewDir(p.positionWS), input.vertexSH,
        input.probeOcclusion);
    return RoadGBufferFragment(input);
}

#if !defined(SHADER_STAGE_COMPUTE)
LoogaGBufferOutput RoadVgResolveFragment(float4 pixel : SV_POSITION, out float depth : SV_Depth)
{
    RoadVgSelectChannels();
    VgResolvePixel p;
    if (!VgLoadResolvePixel(pixel.xy, p)) discard;

    depth = p.depth;
    return RoadVgShade(p, pixel.xy);
}
#endif

#endif
