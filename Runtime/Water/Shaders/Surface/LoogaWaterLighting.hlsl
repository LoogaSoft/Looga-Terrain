#ifndef LOOGA_WATER_LIGHTING_INCLUDED
#define LOOGA_WATER_LIGHTING_INCLUDED

// How the water is lit: the light through the water (absorption, scattering), the reflection
// (probes, sky, screen-space, planar) with Fresnel, and the sun highlight. Bodies and fall sheets use it.

// Fresnel of GodotOceanWaves (after the 'Atlas' GDC talk) for its material roughness of 0.65. Its foam roughness
// uses this value.
half GodotFresnel(half3 normal, half3 view)
{
    const half roughness = 0.65;
    half nv = saturate(dot(normal, view));
    return lerp(pow(1 - nv, 5 * exp(-2.69 * roughness)) / (1 + 22.7 * pow(roughness, 1.5)), 1, 0.02);
}

// GGX sun highlight in the URP light convention (the light color is the radiance times pi).
half3 SunSpecular(half3 normal, half3 view, Light light, float perceptualRoughness, half f0)
{
    half3 halfDir = SafeNormalize(light.direction + view);
    float nh = saturate(dot(normal, halfDir));
    float nl = saturate(dot(normal, light.direction));
    float nv = max(dot(normal, view), 1e-4);
    float vh = saturate(dot(view, halfDir));
    float roughness = max(perceptualRoughness * perceptualRoughness, 0.002);
    float a2 = roughness * roughness;
    float d = nh * nh * (a2 - 1) + 1;
    float distribution = a2 / (PI * d * d);
    float visibility = 0.5 / (nl * sqrt(nv * nv * (1 - a2) + a2) + nv * sqrt(nl * nl * (1 - a2) + a2) + 1e-5);
    float fresnel = f0 + (1 - f0) * pow(1 - vh, 5);
    float specular = min(distribution * visibility * fresnel * PI * nl, 64);
    return specular * light.color * (light.shadowAttenuation * light.distanceAttenuation);
}

// Values of the water light at a pixel. Bodies and fall sheets use the same light.
struct WaterLightInput
{
    float3 positionWS;
    float2 screenUV;
    half3 view;
    // World normals: the lit surface, the mirror normal and the normal of the Fresnel term.
    half3 normal;
    half3 reflectionNormal;
    half3 fresnelNormal;
    // Normal of the waves without the ripple layers: it moves the screen-space reflection lookup.
    half3 screenReflectionNormal;
    // 1 = the pixel reads the screen-space reflection (water bodies), 0 = it does not (fall sheets).
    half screenReflection;
    // The scene behind, refracted, and the length of the light path through the water in meters.
    float2 refractedUV;
    float path;
    // Share of the scene behind that bubbles hide, 0 to 1: cloudy water shows only its scattered light.
    half cloud;
    // Light through the crests, 0 to 1.
    half crestLight;
    half subFoam;
    float perceptualRoughness;
    // Foam area that blurs the reflection, foam that hides the screen reflection and the share of the gloss.
    half foamArea;
    half foam;
    half gloss;
    // Weight of the planar reflection, 0 to 1.
    half planar;
};

// Light of the water without the surface foam: the scene behind absorbed along the path and the light scattered in
// the water, the light through the crests, the foam under the surface, the reflection (probes, screen-space trace,
// planar mirror) with Fresnel and the sun highlight.
half3 WaterLight(WaterLightInput input, Light light, half3 sun)
{
    float3 transmittance = exp(-_Absorption.rgb * _AbsorptionScale * input.path) * (1 - input.cloud);
    half3 scatter = _DeepColor.rgb * (SampleSH(half3(0, 1, 0)) + sun * saturate(light.direction.y));
    half3 refracted = SampleSceneColor(input.refractedUV) * transmittance + scatter * (1 - transmittance);
    half3 sssDir = normalize(light.direction + input.normal * SSSDistortion);
    half sssView = pow(saturate(dot(input.view, -sssDir)), SSSPower);
    refracted += _SSSColor.rgb * sun * (sssView * input.crestLight * _SSSStrength);
    // Under-water foam is lit through the water above it.
    half3 subFoamLit = _FoamColor.rgb * (SampleSH(half3(0, 1, 0)) + sun * saturate(light.direction.y)) *
        exp(-_Absorption.rgb * _AbsorptionScale * SubFoamDepth * 2);
    refracted = lerp(refracted, subFoamLit, input.subFoam * 0.6);

    // The waves move the screen-space reflection lookup, as on a planar mirror. The derivatives are taken here,
    // outside the branches, because they choose the mip level of the lookup.
    float3 ssrTilt = mul((float3x3)UNITY_MATRIX_V,
        float3(input.screenReflectionNormal.x, 0, input.screenReflectionNormal.z));
    float2 ssrUV = input.screenUV + ssrTilt.xy * _ScreenReflectionDistortion;
    float2 ssrUVDx = ddx(ssrUV);
    float2 ssrUVDy = ddy(ssrUV);
    half3 reflectDir = reflect(-input.view, input.reflectionNormal);
    reflectDir.y = abs(reflectDir.y);
    half3 reflection = GlossyEnvironmentReflection(reflectDir, input.positionWS, input.perceptualRoughness, 1,
        input.screenUV);
    // The screen reflection of the previous frame's final color holds the fog of the fog pass. The probe reflection
    // (the sky) then gets the fog that the fog pass gives the sky in the reflected direction (height fog to the far
    // plane), so the hits and the misses match (as Unreal reflection captures hold the fog).
    [branch] if (_LoogaWaterSsrParams.y > 0 && _LoogaWaterReflectionColorParams.z > 0 && input.screenReflection > 0)
    {
        float4 skyFog = GetLoogaAtmosphereFog(_WorldSpaceCameraPos.xyz + reflectDir * _ProjectionParams.z, false);
        reflection = reflection * skyFog.a + skyFog.rgb;
    }
    const half f0 = 0.02;
    half fresnel = min(f0 + (1 - f0) * pow(1 - saturate(dot(input.fresnelNormal, input.view)), _FresnelPower),
        _FresnelMax);
    // Screen-space reflection of the scene. The probe reflection stays where the trace found nothing. Where the
    // reflection is almost invisible (steep views with low Fresnel, dense foam) the water does not read it, and it fades
    // in above that limit, so the edge does not show. Water at the height of a planar reflection shows the mirrored
    // scene instead, which also holds what is not on the screen.
    half visibleReflection = _ScreenReflection * fresnel * (1 - input.foam);
    [branch] if (_LoogaWaterSsrParams.y > 0 && input.screenReflection > 0 &&
        visibleReflection > MinimumScreenReflection && input.planar < 1)
    {
        half4 screen = SampleScreenReflection(ssrUV, ssrUVDx, ssrUVDy);
        half fadeIn = saturate(visibleReflection / MinimumScreenReflection - 1);
        half3 screenColor = screen.rgb / max(screen.a, 1e-3);
        reflection = lerp(reflection, screenColor,
            saturate(screen.a) * _ScreenReflection * fadeIn * (1 - input.foamArea * 0.6));
    }
    [branch] if (input.planar > 0)
    {
        float3 tilt = mul((float3x3)UNITY_MATRIX_V, float3(input.reflectionNormal.x, 0, input.reflectionNormal.z));
        float2 planarUV = input.screenUV + tilt.xy * _LoogaPlanarReflectionParams.w;
        // Rough far water reads a blurred mip.
        float lod = input.perceptualRoughness * 0.5 * _LoogaPlanarReflectionParams.z;
        half3 mirrored = SAMPLE_TEXTURE2D_LOD(_LoogaPlanarReflection, sampler_LinearClamp, planarUV, lod).rgb;
        reflection = lerp(reflection, mirrored, input.planar * (1 - input.foamArea * 0.6));
    }
    reflection *= ReflectionStrength;
    [branch] if (_ReflectionLimit > 0)
    {
        // Soft limit: the reflection is unchanged up to half the limit and rolls off toward the limit above it.
        half limit = _ReflectionLimit * max(Luminance(SampleSH(half3(0, 1, 0))), 1e-3);
        half knee = 0.5 * limit;
        half luminance = Luminance(reflection);
        half rolled = luminance <= knee ? luminance :
            knee + (limit - knee) * (1 - exp(-(luminance - knee) / (limit - knee)));
        reflection *= rolled / max(luminance, 1e-4);
    }
    half3 color = lerp(refracted, reflection, fresnel * input.gloss);
    color += SunSpecular(input.reflectionNormal, input.view, light, input.perceptualRoughness, f0) *
        (SunStrength * input.gloss);
    return color;
}

#endif
