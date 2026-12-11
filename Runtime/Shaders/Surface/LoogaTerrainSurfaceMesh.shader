// Mesh target of the Looga terrain surface: a mesh over the terrain ground shows the terrain surface of that ground
// with the same shading code as the terrain, for example the soil on top of a cliff wall. LoogaTerrainSurface creates
// the material at run time. LoogaTerrainGroundBlock sets the control maps and the tile through the renderer property
// block. Each vertex holds the offset to the terrain point that it shows and a cover weight: below a weight of 1 the
// mesh ends along a ragged edge. The mesh casts a shadow only where the vertex says so, for example from a rounded
// cliff edge; where it lies on the terrain, the terrain casts.
Shader "Looga/Terrain/Surface (Mesh)"
{
    Properties
    {
        [HideInInspector] _LoogaAlbedoArray("Albedo and Height Array", 2DArray) = "" {}
        [HideInInspector] _LoogaNormalArray("Normal Array", 2DArray) = "" {}
        [HideInInspector] _LoogaMaskArray("Smoothness, Occlusion and Metallic Array (Quality)", 2DArray) = "" {}
        [HideInInspector] _LoogaLayerProps("Layer Properties", 2D) = "black" {}
        [HideInInspector] _LoogaSurfaceUV("World UV Scale and Offset", Vector) = (1, 1, 0, 0)
        [HideInInspector] _LoogaSurfaceBlend("Blend", Vector) = (0, 4, 0.2, 0)
        [HideInInspector] _LoogaSurfaceHybrid("Hybrid Blend Distances", Vector) = (40, 120, 0, 0)
        [HideInInspector] _LoogaSurfaceEdge("Blend Edge", Vector) = (1.5, 0.5, 0.25, 1.5)
        [HideInInspector] _LoogaSurfaceStochastic("Stochastic", Vector) = (1, 1, 0.2, 0)
        [HideInInspector] _LoogaSurfaceLuminance("Saturation Luminance", Vector) = (0.2126, 0.7152, 0.0722, 0)
        [HideInInspector] _LoogaSurfaceDebug("Debug", Vector) = (0, 0, 0, 0)

        // Anti-tiling. LoogaTerrainSurface.ApplyTo writes these. A strength of 0 turns a feature off.
        [HideInInspector] _LoogaDetailNoise("Detail Noise", Vector) = (0.25, 0, 80, 0)
        [HideInInspector] _LoogaDistanceNoise("Distance Noise", Vector) = (0.005, 0, 60, 300)
        [HideInInspector] _LoogaNormalNoise1("Normal Noise 1", Vector) = (0.03125, 0, 0, 0)
        [HideInInspector] _LoogaNormalNoise2("Normal Noise 2", Vector) = (0.03125, 0, 0, 0)
        [HideInInspector] _LoogaNormalNoise3("Normal Noise 3", Vector) = (0.03125, 0, 0, 0)
        [HideInInspector] _LoogaNoiseHeight("Noise Height", Vector) = (0.25, 0, 0, 0)
        [HideInInspector] _LoogaControlNoise("Control UV Noise", Vector) = (0.333, 0, 0, 0)
        [HideInInspector] _LoogaResample("Distance Resample", Vector) = (0.25, 60, 250, 0)
        [HideInInspector] _LoogaResampleBlend("Distance Resample Blend", Vector) = (0, 0, 0, 0.02)
        [HideInInspector] _LoogaResampleNoise("Distance Resample Noise", Vector) = (0.5, 1, 11, 1)
        [HideInInspector] _LoogaTriplanar("Triplanar", Vector) = (0, 4, 0.978, 0.906)
        [HideInInspector] _LoogaTriplanar2("Triplanar 2", Vector) = (0, 0.2, 1, 0.05)
        [HideInInspector] _LoogaParallax("Parallax", Vector) = (0, 8, 25, 12)
        [HideInInspector] _LoogaParallaxShadow("Parallax Shadow", Vector) = (0, 6, 0.25, 0)
        [HideInInspector] _LoogaWorldColor("World Colour", Vector) = (0, 0, 50, 500)
        [HideInInspector] _LoogaWorldColor2("World Colour 2", Vector) = (0, -1, -2, 0)
        [HideInInspector] _LoogaGroundCover("Ground Cover", Vector) = (0, 30, 130, 2.5)
        [HideInInspector] _LoogaGroundCoverShade("Ground Cover Shade", Vector) = (0.55, 0.3, 0.1, 1)
        [HideInInspector] _LoogaGroundCoverSoil("Ground Cover Soil", Vector) = (0.2, 0.6, 0.75, 0)
        [HideInInspector] _LoogaGroundCoverView("Ground Cover View", Vector) = (0.35, 0.6, 1, 25)
        [HideInInspector] _LoogaGroundCoverDense("Ground Cover Dense", Vector) = (0.3, 0.65, 1, 0)
        [HideInInspector] _LoogaGroundCoverDetail("Ground Cover Detail", Vector) = (0, 0, 0, 0)
        [HideInInspector] _LoogaFarDetail("Far Detail", Vector) = (0, 0, 1, 1)
        [HideInInspector] _LoogaSurfaceFade("Surface Fade", Vector) = (0, 1, 0, 0)
        [HideInInspector] _LoogaFarStrata("Far Strata", Vector) = (0, 0, 0, 0)
        [HideInInspector] _LoogaFarCurvature("Far Curvature", Vector) = (0, 4, 1, 0)
        [HideInInspector] _LoogaFieldWetness("Field Wetness", Vector) = (0, 0, 0, 1)
        [HideInInspector] _LoogaFieldChannel("Field Channel", Vector) = (0, 0, 0, 1)
        [HideInInspector] _LoogaFieldRim("Field Rim", Vector) = (0, 0, 0, 1)
        [HideInInspector] _LoogaFieldFoot("Field Foot", Vector) = (0, 0, 0, 0)
        [HideInInspector] _LoogaFieldFootRange("Field Foot Range", Vector) = (0, 1, 0, 0)
        [HideInInspector] _LoogaDetailNoiseTex("Detail Noise Texture", 2D) = "gray" {}
        [HideInInspector] _LoogaDistanceNoiseTex("Distance Noise Texture", 2D) = "gray" {}
        [HideInInspector] _LoogaNormalNoiseTex1("Normal Noise Texture 1", 2D) = "bump" {}
        [HideInInspector] _LoogaNormalNoiseTex2("Normal Noise Texture 2", 2D) = "bump" {}
        [HideInInspector] _LoogaNormalNoiseTex3("Normal Noise Texture 3", 2D) = "bump" {}

        // Per tile. LoogaTerrainGroundBlock sets these through the renderer property block.
        [HideInInspector] _LoogaControlTexelSize("Control Texel Size", Vector) = (0.0009765625, 0.0009765625, 1024, 1024)
        [HideInInspector] _LoogaTerrainSize("Terrain Size", Vector) = (1000, 1000, 0.001, 0.001)
        [HideInInspector] _LoogaControlCount("Control Count", Float) = 0
        [HideInInspector] _LoogaSurfaceFields("Surface Fields", 2D) = "gray" {}
        [HideInInspector] _Control0("Control 0", 2D) = "red" {}
        [HideInInspector] _Control1("Control 1", 2D) = "black" {}
        [HideInInspector] _Control2("Control 2", 2D) = "black" {}
        [HideInInspector] _Control3("Control 3", 2D) = "black" {}
        [HideInInspector] _Control4("Control 4", 2D) = "black" {}
        [HideInInspector] _Control5("Control 5", 2D) = "black" {}
        [HideInInspector] _Control6("Control 6", 2D) = "black" {}
        [HideInInspector] _Control7("Control 7", 2D) = "black" {}
        [HideInInspector] _LoogaControlPacked("Control Packed", Vector) = (0, 0, 0, 0)
        [HideInInspector] _LoogaControlIndex("Control Index", 2D) = "black" {}
        [HideInInspector] _LoogaControlWeight("Control Weight", 2D) = "black" {}

        // _GroundTile (the terrain tile, per renderer) is not a material property: it is outside UnityPerMaterial, and
        // a BatchRendererGroup refuses a material property there (the GPU caster scene of Looga Shadows draws the
        // ShadowCaster pass). LoogaTerrainGroundBlock sets it.
    }

    SubShader
    {
        // The ragged edge clips pixels, so the mesh is alpha tested. In an opaque queue the Looga occluder depth prepass
        // drew it, and the terrain behind its clipped pixels was missing.
        Tags
        {
            "RenderType" = "TransparentCutout" "RenderPipeline" = "UniversalPipeline" "UniversalMaterialType" = "Lit" "LoogaForwardPass" = "TransparentOnly"
            "Queue" = "AlphaTest" "IgnoreProjector" = "False"
        }

        Pass
        {
            Name "GBuffer"
            Tags { "LightMode" = "UniversalGBuffer" }
            Stencil
            {
                Ref 96
                Comp Always
                Pass Replace
                WriteMask 96
            }

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex LoogaTerrainLitVertex
            #pragma fragment LoogaTerrainGBufferFragment
            #pragma shader_feature_local_fragment _ LOOGA_SURFACE_PACK_QUALITY
            #pragma shader_feature_local_fragment _ LOOGA_SURFACE_TRIPLANAR
            #pragma shader_feature_local_fragment _ LOOGA_SURFACE_HEIGHT_BLEND
            #pragma exclude_renderers gles3 glcore
            #pragma multi_compile_fragment _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _SCREEN_SPACE_IRRADIANCE
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile_fragment _ LIGHTMAP_BICUBIC_SAMPLING
            #pragma multi_compile _ DYNAMICLIGHTMAP_ON
            #pragma multi_compile_fragment _ _RENDER_PASS_ENABLED
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #pragma multi_compile_fragment _ _DBUFFER_MRT1 _DBUFFER_MRT2 _DBUFFER_MRT3
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"
            #pragma require cubearray

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #include "Packages/com.loogasoft.loogagraphicspro/Includes/LoogaModelParameters.hlsl"
            #define LOOGA_DISABLE_MODEL_REFLECTIONS 1
            #define LOOGA_LITE_MATERIAL 1
            #include "Packages/com.loogasoft.loogagraphicspro/Includes/LoogaLightingHelpers.hlsl"
            #define LOOGA_TERRAIN_MESH 1
            #define LOOGA_TERRAIN_LIT_PASS 1
            #define LOOGA_TERRAIN_GBUFFER 1
            #include "Packages/com.loogasoft.loogaterrain/Runtime/Shaders/Surface/LoogaTerrainSurfaceNativePasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "ForwardLit"
            Tags { "LightMode" = "UniversalForward" }

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex LoogaTerrainLitVertex
            #pragma fragment LoogaTerrainForwardFragment
            #pragma shader_feature_local_fragment _ LOOGA_SURFACE_PACK_QUALITY
            #pragma shader_feature_local_fragment _ LOOGA_SURFACE_TRIPLANAR
            #pragma shader_feature_local_fragment _ LOOGA_SURFACE_HEIGHT_BLEND
            #pragma multi_compile _ _MAIN_LIGHT_SHADOWS _MAIN_LIGHT_SHADOWS_CASCADE _MAIN_LIGHT_SHADOWS_SCREEN
            #pragma multi_compile _ _ADDITIONAL_LIGHTS_VERTEX _ADDITIONAL_LIGHTS
            #pragma multi_compile _ LIGHTMAP_SHADOW_MIXING
            #pragma multi_compile _ SHADOWS_SHADOWMASK
            #pragma multi_compile _ _LIGHT_LAYERS
            #pragma multi_compile _ _CLUSTER_LIGHT_LOOP
            #pragma multi_compile _ EVALUATE_SH_MIXED EVALUATE_SH_VERTEX
            #pragma multi_compile_fragment _ _ADDITIONAL_LIGHT_SHADOWS
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BLENDING
            #pragma multi_compile_fragment _ _REFLECTION_PROBE_BOX_PROJECTION
            #pragma multi_compile_fragment _ _SHADOWS_SOFT _SHADOWS_SOFT_LOW _SHADOWS_SOFT_MEDIUM _SHADOWS_SOFT_HIGH
            #pragma multi_compile_fragment _ _SCREEN_SPACE_OCCLUSION
            #pragma multi_compile _ DIRLIGHTMAP_COMBINED
            #pragma multi_compile _ LIGHTMAP_ON
            #pragma multi_compile _ DYNAMICLIGHTMAP_ON
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Fog.hlsl"
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/ProbeVolumeVariants.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Lighting.hlsl"
            #define LOOGA_TERRAIN_MESH 1
            #define LOOGA_TERRAIN_LIT_PASS 1
            #define LOOGA_TERRAIN_FORWARD 1
            #include "Packages/com.loogasoft.loogaterrain/Runtime/Shaders/Surface/LoogaTerrainSurfaceNativePasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode" = "ShadowCaster" }
            ZWrite On
            ColorMask 0

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex LoogaTerrainShadowVertex
            #pragma fragment LoogaTerrainDepthFragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            // The GPU caster scene of Looga Shadows (BatchRendererGroup) draws generated meshes, such as cave
            // entrances, with this variant.
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            #define LOOGA_TERRAIN_MESH 1
            #define LOOGA_TERRAIN_DEPTH_PASS 1
            #define LOOGA_TERRAIN_SHADOW_PASS 1
            #include "Packages/com.loogasoft.loogaterrain/Runtime/Shaders/Surface/LoogaTerrainSurfaceNativePasses.hlsl"
            ENDHLSL
        }

        // Looga Shadows page writes (LoogaShadowPageWrite.hlsl): the ShadowCaster pass into the shadow pages.
        Pass
        {
            Name "LoogaShadowPages"
            Tags { "LightMode" = "LoogaShadowPages" }
            ZWrite Off
            ZTest Always
            ColorMask 0

            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex LoogaTerrainShadowVertex
            #pragma fragment LoogaTerrainShadowPageFragment
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            #define LOOGA_TERRAIN_MESH 1
            #define LOOGA_TERRAIN_DEPTH_PASS 1
            #define LOOGA_TERRAIN_SHADOW_PASS 1
            #define LOOGA_SHADOW_PAGE_WRITE 1
            #include "Packages/com.loogasoft.loogaterrain/Runtime/Shaders/Surface/LoogaTerrainSurfaceNativePasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthOnly"
            Tags { "LightMode" = "DepthOnly" }
            ZWrite On
            ColorMask R

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex LoogaTerrainDepthVertex
            #pragma fragment LoogaTerrainDepthFragment

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            #define LOOGA_TERRAIN_MESH 1
            #define LOOGA_TERRAIN_DEPTH_PASS 1
            #include "Packages/com.loogasoft.loogaterrain/Runtime/Shaders/Surface/LoogaTerrainSurfaceNativePasses.hlsl"
            ENDHLSL
        }

        Pass
        {
            Name "DepthNormals"
            Tags { "LightMode" = "DepthNormals" }
            ZWrite On

            HLSLPROGRAM
            #pragma target 3.5
            #pragma vertex LoogaTerrainDepthVertex
            #pragma fragment LoogaTerrainDepthNormalsFragment
            #pragma multi_compile_fragment _ _GBUFFER_NORMALS_OCT
            #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/RenderingLayers.hlsl"

            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
            #define LOOGA_TERRAIN_MESH 1
            #define LOOGA_TERRAIN_DEPTH_PASS 1
            #include "Packages/com.loogasoft.loogaterrain/Runtime/Shaders/Surface/LoogaTerrainSurfaceNativePasses.hlsl"
            ENDHLSL
        }
    }
}
