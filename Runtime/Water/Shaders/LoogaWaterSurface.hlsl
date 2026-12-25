#ifndef LOOGA_WATER_SURFACE_INCLUDED
#define LOOGA_WATER_SURFACE_INCLUDED

// Surface of Looga/Water: the water of bodies and channels and, with _WATER_FALL, the sheets of falling water. Both use
// the same lighting, reflection, refraction and foam code, so a body and the fall that it feeds look like one surface.
// The code is in the modules of the Surface folder, in the order below (each module uses only the ones
// before it). The entry points of the passes of LoogaWater.shader are at the end of this file.

#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
#include "Packages/com.loogasoft.loogagraphicspro/Shadows/Runtime/Shaders/LoogaTransparentShadowPages.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareDepthTexture.hlsl"
#include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DeclareOpaqueTexture.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/LoogaWaterWaves.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/LoogaWaterFoam.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/LoogaShoreSwash.hlsl"
// Height fog and aerial perspective of Looga Atmosphere. Off (no change) without an active Looga Sky Atmosphere.
#include "Packages/com.loogasoft.loogagraphicspro/Atmosphere/Runtime/Shaders/LoogaAtmosphereCommon.hlsl"
#include "Packages/com.loogasoft.loogagraphicspro/Atmosphere/Runtime/Shaders/LoogaAtmosphereFog.hlsl"

#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/Surface/LoogaWaterInput.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/Surface/LoogaWaterCommon.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/Surface/LoogaWaterFlow.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/Surface/LoogaWaterShoreWaves.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/Surface/LoogaWaterOcean.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/Surface/LoogaWaterSurfaceFoam.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/Surface/LoogaWaterReflection.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/Surface/LoogaWaterLighting.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/Surface/LoogaWaterBody.hlsl"
#include "Packages/com.loogasoft.loogaterrain/Runtime/Water/Shaders/Surface/LoogaWaterFall.hlsl"

// Depth of the water surface where it hides what is behind it, for the transparent objects after the water
// (LoogaWaterReflectionFeature, Surface Depth). The clips are the same as in the surface pass.
// For the screen-space reflection trace (_LoogaWaterReflectionDepthPass) a body writes the depth of its calm surface
// (the height before the waves) along the view ray, so the mirror plane of the trace does not move with the waves.
// The ripples move the reflection lookup in the water shader instead.
// In the merged draw (_LoogaWaterMergedDepthPass) the depth target gets the surface depth and the color target (red,
// alpha blend) gets the calm depth of the bodies. A fall sheet writes alpha 0, so it keeps the calm depth behind it.
float4 WaterDepthFragment(Varyings input, out float depth : SV_Depth) : SV_Target
{
    depth = input.positionCS.z;
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    #if defined(_WATER_FALL)
    FallSurface fall = EvaluateFall(input);
    half bodyAlpha = input.extra.w < 0.5
        ? saturate((fall.sceneEye - fall.surfaceEye) / max(_EdgeFade, 1e-3)) * saturate(input.flow.z) *
            (1 - fall.clearShow)
        : 0;
    clip(fall.alpha + bodyAlpha * (1 - fall.alpha) - 0.5);
    #else
    float2 weld = WaterWeld(input.surface.xy);
    #if defined(_OCEAN_WAVES)
    OceanGridClip(input.surface.xy, input.positionCS, input.positionWS.y, weld);
    #endif
    clip(weld.y > 0.5 && weld.x > 0 ? -1 : 1);
    float2 screenUV = GetNormalizedScreenSpaceUV(input.positionCS);
    float thickness = LinearEyeDepth(WaterSceneDepth(screenUV), _ZBufferParams) -
        LinearEyeDepth(input.positionWS, GetWorldToViewMatrix());
    clip(saturate(thickness / max(_EdgeFade, 1e-3)) * saturate(input.flow.z) - 0.5);
    bool merged = _LoogaWaterMergedDepthPass > 0.5;
    float calmDepth = depth;
    [branch] if (merged || _LoogaWaterReflectionDepthPass > 0.5)
    {
        float3 ray = input.positionWS - _WorldSpaceCameraPos.xyz;
        float calmT = (input.flow.w - _WorldSpaceCameraPos.y) / (abs(ray.y) > 1e-4 ? ray.y : -1e-4);
        if (calmT > 0)
        {
            float3 calmWS = _WorldSpaceCameraPos.xyz + ray * calmT;
            float4 calmCS = TransformWorldToHClip(calmWS);
            calmDepth = calmCS.z / calmCS.w;
        }
    }
    depth = _LoogaWaterReflectionDepthPass > 0.5 ? calmDepth : depth;
    return float4(calmDepth, 0, 0, merged ? 1 : 0);
    #endif
    return 0;
}

// The planar reflection camera does not show water: its opaque and depth textures are not for water. A vertex
// outside the clip volume removes the triangle before the waves cost anything.
Varyings WaterVertex(Attributes input)
{
    Varyings output;
    bool skip = _LoogaWaterPlanarPass > 0.5;
    #if defined(_WATER_FALL)
    // Fall sheets have no screen-space reflection, so they do not draw into its water depth.
    skip = skip || _LoogaWaterReflectionDepthPass > 0.5;
    #endif
    [branch] if (skip)
    {
        output = (Varyings)0;
        output.positionCS = float4(2, 2, 2, 1);
    }
    else
    {
        #if defined(_WATER_FALL)
        output = FallVertex(input);
        #else
        output = BodyVertex(input);
        #endif
    }
    return output;
}

half4 WaterFragment(Varyings input) : SV_Target
{
    UNITY_SETUP_INSTANCE_ID(input);
    UNITY_SETUP_STEREO_EYE_INDEX_POST_VERTEX(input);
    #if defined(_WATER_FALL)
    return FallFragment(input);
    #else
    // The body ends exactly on the weld line of a fall sheet.
    float2 weld = WaterWeld(input.surface.xy);
    #if defined(_OCEAN_WAVES)
    OceanGridClip(input.surface.xy, input.positionCS, input.positionWS.y, weld);
    #endif
    clip(weld.y > 0.5 && weld.x > 0 ? -1 : 1);
    BodyInput body;
    body.positionWS = input.positionWS;
    body.positionCS = input.positionCS;
    body.grid = input.surface.xy;
    body.flow = input.flow.xy;
    body.flowAlpha = input.flow.z;
    body.surfaceHeight = input.flow.w;
    body.regime = input.regime;
    body.vertexShoreHeight = input.surface.z;
    body.lipDistance = WeldLipDistance(weld);
    body.up = half3(0, 1, 0);
    half alpha;
    bool cut;
    half3 color = ShadeBody(body, alpha, cut);
    clip(cut ? -1 : 1);
    color = MixFog(color, input.surface.w);
    color = ApplyLoogaAtmosphereFog(color, input.positionWS);
    return half4(color, alpha);
    #endif
}

#endif
