#ifndef LOOGA_ROCK_FACE_VG_RESOLVE_INCLUDED
#define LOOGA_ROCK_FACE_VG_RESOLVE_INCLUDED

// Virtual geometry material of the rock face surface, for Kubera/Rock Face and Looga/Rock Face (contract:
// LoogaVgResolve.hlsl). For each pixel of a virtual geometry instance, it rebuilds the visible triangle, interpolates the
// vertex channels of the rock mesh with their pixel steps, runs RockSurface with these analytic derivatives, and gives
// the Looga Lite G-buffer, as the G-buffer passes of Kubera/Rock Face and Looga/Rock Face do for meshes.
// The "VgResolve" pass (RockVgResolveFragment) and the compute shading (Resources/LoogaRockFaceVgShade.compute) both
// call RockVgShade.
//
// The pass or compute shader includes Lighting.hlsl and LoogaLightingHelpers.hlsl (with LOOGA_LITE_MATERIAL) before
// this file, and does not include LoogaRockFaceForward.hlsl itself: this file includes it with the resolve derivatives.
//
// The vertex channels of a rock mesh: normal (w = show), color, UV0 = asset UV (_ROCK_UV), UV1 = ground offset,
// UV2 = surface masks, UV3 = cave shade and crack distance.

#if defined(LOOGA_ROCK_FACE_FORWARD_INCLUDED) && !defined(LOOGA_ROCK_VG_RESOLVE)
#error "A VgResolve pass includes LoogaRockFaceVgResolve.hlsl instead of LoogaRockFaceForward.hlsl."
#endif

#define LOOGA_ROCK_VG_RESOLVE 1
#include "Packages/com.loogasoft.loogagraphicspro/VirtualGeometry/Rendering/ShaderLibrary/LoogaVgResolve.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Geology/LoogaRockFaceForward.hlsl"

// Call it before VgLoadResolvePixel: only the vertex channels that the material uses (the mesh path gets them all as
// free vertex inputs).
void RockVgSelectChannels()
{
    VgResolveChannels = VG_CHANNEL_BIT(VG_CHANNEL_NORMAL) | VG_CHANNEL_BIT(VG_CHANNEL_COLOR);
#if defined(_ROCK_UV)
    bool masksFromColor = _AssetVertexMasks > 0.5h;
    VgResolveChannels |= VG_CHANNEL_BIT(VG_CHANNEL_UV0);
    if (_RockDetailUVSet > 0.5h) VgResolveChannels |= VG_CHANNEL_BIT(VG_CHANNEL_UV1);
#else
    bool masksFromColor = false;
#endif
#if defined(_GROUND_TERRAIN)
    VgResolveChannels |= VG_CHANNEL_BIT(VG_CHANNEL_UV1);
#endif
    if (_RockMasks > 0.5h && !masksFromColor) VgResolveChannels |= VG_CHANNEL_BIT(VG_CHANNEL_UV2);
    if (_LoogaCaveShade > 0.5h || _CrackLineWidth > 0.0h) VgResolveChannels |= VG_CHANNEL_BIT(VG_CHANNEL_UV3);
}

// The G-buffer values of one virtual geometry pixel (VgLoadResolvePixel returned true). pixel: the pixel center.
LoogaGBufferOutput RockVgShade(VgResolvePixel p, float2 pixel)
{
    VgAttribute color = VgResolveInput(p, VG_CHANNEL_COLOR);
    VgAttribute masks = (VgAttribute)0;
    masks.value = float4(0.0, 0.5, 0.0, 0.0);
    [branch]
    if (_RockMasks > 0.5h)
    {
#if defined(_ROCK_UV)
        // Asset vertex masks come from the color channel, which is already read. The edge derivative is the one of
        // curvature (green).
        if (_AssetVertexMasks > 0.5h)
        {
            masks.value = (float4)RockAssetVertexMasks((half4)color.value);
            masks.dx.x = color.dx.y * _AssetVertexMaskGain.y;
            masks.dy.x = color.dy.y * _AssetVertexMaskGain.y;
        }
        else
#endif
        {
            masks = VgResolveInput(p, VG_CHANNEL_UV2);
        }
    }
    VgAttribute cave = (VgAttribute)0;
    cave.value = float4(0.0, 10.0, 0.0, 0.0);
    [branch]
    if (_LoogaCaveShade > 0.5h || _CrackLineWidth > 0.0h)
    {
        cave = VgResolveInput(p, VG_CHANNEL_UV3);
    }
    RockVgDerivatives = (RockDerivatives)0;
    RockVgDerivatives.positionDx = p.positionDx;
    RockVgDerivatives.positionDy = p.positionDy;
    RockVgDerivatives.edgeDx = masks.dx.x;
    RockVgDerivatives.edgeDy = masks.dy.x;
    RockVgDerivatives.crackDx = cave.dx.y;
    RockVgDerivatives.crackDy = cave.dy.y;
    RockVgDerivatives.worldToObject = p.instance.worldToObject;

    // The values that RockVertex and the interpolation give a mesh pixel.
    Varyings input = (Varyings)0;
    input.positionCS = float4(pixel, p.depth, 1.0);
    input.positionWS = p.positionWS;
    input.normalWS = (half3)VgResolveNormalWS(p);
    input.show = 1.0h;
    input.color = (half4)color.value;
#if defined(_GROUND_TERRAIN)
    input.groundOffset = VgResolveInput(p, VG_CHANNEL_UV1).value.xy;
#endif
#if defined(_ROCK_UV)
    VgAttribute uv = VgResolveInput(p, VG_CHANNEL_UV0);
    input.uv = float4(uv.value.xy, 0.0, 0.0);
    RockVgDerivatives.uvDx = uv.dx.xy;
    RockVgDerivatives.uvDy = uv.dy.xy;
    // The tiled rock layer can use UV1 (_RockDetailUVSet). The channel is read only then.
    [branch]
    if (_RockDetailUVSet > 0.5h)
    {
        VgAttribute uv1 = VgResolveInput(p, VG_CHANNEL_UV1);
        input.uv.zw = uv1.value.xy;
        RockVgDerivatives.uv1Dx = uv1.dx.xy;
        RockVgDerivatives.uv1Dy = uv1.dy.xy;
    }
    input.color = half4(0.5h, 0.5h, 0.5h, 0.0h);
    input.groundOffset = _RockGroundCenter.w > 0.0 ? _RockGroundCenter.xz - p.positionWS.xz : float2(0, 0);
#endif
    input.masks = (half4)masks.value;
    input.caveShade = half2(_LoogaCaveShade > 0.5h ? saturate(cave.value.x) : 0.0h,
        _CrackLineWidth > 0.0h ? cave.value.y : 10.0h);
    OUTPUT_SH4(p.positionWS, input.normalWS.xyz, GetWorldSpaceNormalizeViewDir(p.positionWS), input.vertexSH,
        input.probeOcclusion);

    half3 albedo;
    half3 normalWS;
    half smoothness;
    half occlusion;
    RockSurface(input, albedo, normalWS, smoothness, occlusion);

    half metallic = 0.0h;
    half3 specularF0 = kDielectricSpec.rgb;
    ApplyLoogaDBuffer(input.positionCS, albedo, normalWS, metallic, specularF0, occlusion, smoothness);

    // GBuffer3 gets the diffuse GI only, as in the G-buffer pass of Kubera/Rock Face.
    half3 bakedGI;
    half4 shadowMask;
    LOOGA_SAMPLE_UNOCCLUDED_BAKED_LIGHTING(input, normalWS, 1.0h - smoothness, GetDefaultLoogaModelParameters(),
        bakedGI, shadowMask);
    half3 diffuseColor = GetLoogaDiffuseColor(albedo, metallic, specularF0);

    LoogaGBufferOutput output;
    output.GBuffer0 = half4(albedo, PackLoogaMaterialFlags(GetLoogaCommonMaterialFlags()));
    output.GBuffer1 = half4(PackLoogaGBufferSpecular(metallic, specularF0), occlusion);
    output.GBuffer2 = half4(PackGBufferNormal(normalWS), smoothness);
    output.GBuffer3 = PackLoogaGBufferLighting(0.0h, EvaluateLoogaBakedDiffuse(diffuseColor, bakedGI, occlusion), 0.0h,
        input.positionWS, normalWS);
    FillLoogaGBufferExtraOutputs(output, input.positionCS.z, shadowMask);
    return output;
}

#if !defined(SHADER_STAGE_COMPUTE)
LoogaGBufferOutput RockVgResolveFragment(float4 pixel : SV_POSITION, out float depth : SV_Depth)
{
    RockVgSelectChannels();
    VgResolvePixel p;
    if (!VgLoadResolvePixel(pixel.xy, p)) discard;

    depth = p.depth;
    return RockVgShade(p, pixel.xy);
}
#endif

#endif
