Shader "Hidden/Looga/Terrain/BatchedShadows"
{
    // Terrain shadow casters of the shadow BatchRendererGroup (TerrainShadowGroup). One tile per draw. The visible
    // instance value of each instance is a packed light-space patch. The SRP Batcher, which BatchRendererGroup draws
    // use, needs each UnityPerMaterial value as a property.
    Properties
    {
        [HideInInspector] _DrawPatchCount ("Patch Count", Integer) = 64
        [HideInInspector] _DrawHeightResolution ("Height Resolution", Integer) = 1025
        [HideInInspector] _ShadowTile ("Shadow Tile", Integer) = 0
        [HideInInspector] _ShadowLevelStride ("Shadow Level Stride", Integer) = 0
        // x: camera error pixels, y: shadow error texels of the tile (TerrainShadowGroup.CasterLifts).
        [HideInInspector] _ShadowLiftScale ("Shadow Lift Scale", Vector) = (0, 0, 0, 0)
        // Declared, so an editor scene save keeps the bindings of the runtime materials (TerrainShadowGroup binds them
        // only when a tile changes).
        [HideInInspector][NoScaleOffset] _ShadowHeight ("Shadow Height", 2D) = "black" {}
        [HideInInspector][NoScaleOffset] _ShadowHoles ("Shadow Holes", 2D) = "white" {}
    }
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        HLSLINCLUDE
        #include_with_pragmas "Packages/com.unity.render-pipelines.universal/ShaderLibrary/DOTS.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
        #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Shadows.hlsl"
        struct Tile { float4 origin; float4 size; float4 quality; };
        StructuredBuffer<Tile> _DrawTiles;
        StructuredBuffer<float4> _DrawNeighbors;
        StructuredBuffer<uint> _DrawLod;
        Texture2D<float> _ShadowHeight;
        Texture2D<float> _ShadowHoles;
        // The caster lift of each split (TerrainShadowGroup.CasterLifts): x per camera error pixel at the far edge of
        // the split, y per shadow error texel, z per camera error pixel and metre of camera distance. 0 where the shadow
        // patches follow the camera patches. Entry LOOGA_LIFT_CAMERA holds the camera position.
        StructuredBuffer<float4> _ShadowSplitLift;
        #define LOOGA_LIFT_CAMERA 8
        SamplerState sampler_linear_clamp;
        SamplerState sampler_point_clamp;
        CBUFFER_START(UnityPerMaterial)
            uint _DrawPatchCount;
            uint _DrawHeightResolution;
            uint _ShadowTile;
            uint _ShadowLevelStride;
            float4 _ShadowLiftScale;
        CBUFFER_END
        static uint _DrawLodBase;
        float3 _LightDirection;
        float3 _LightPosition;
        // Global, in meters (LoogaShadowGround.cs): displaced ground goes below the heights of the terrain.
        float _LoogaShadowGroundLowering;
        uint LoogaNeighborSize(float2 cell)
        {
            int tile = _ShadowTile;
            float4 neighbors = _DrawNeighbors[tile];
            if (cell.x < 0 && neighbors.x >= 0.0) { tile = (int)neighbors.x; cell.x = _DrawPatchCount - 1; }
            else if (cell.x >= (float)_DrawPatchCount && neighbors.y >= 0.0) { tile = (int)neighbors.y; cell.x = 0; }
            else if (cell.y < 0 && neighbors.z >= 0.0) { tile = (int)neighbors.z; cell.y = _DrawPatchCount - 1; }
            else if (cell.y >= (float)_DrawPatchCount && neighbors.w >= 0.0) { tile = (int)neighbors.w; cell.y = 0; }
            uint2 index = (uint2)clamp(floor(cell), 0, _DrawPatchCount - 1);
            return _DrawLod[_DrawLodBase + tile * _DrawPatchCount * _DrawPatchCount + index.y * _DrawPatchCount + index.x];
        }
        // Packed patch: x 7 bits, y 7 bits, size 8 bits, split 4 bits from bit 22, level of a page write from bit 26. Each
        // split has its own LOD map.
        float2 LoogaPatchUV(float2 grid, uint packed)
        {
            _DrawLodBase = ((packed >> 22) & 15u) * _ShadowLevelStride;
            float3 patch = float3(packed & 127, (packed >> 7) & 127, (packed >> 14) & 255);
            float2 cell = patch.xy + grid * patch.z;
            if (grid.x < 0.0001 || grid.x > 0.9999)
            {
                float side = grid.x < 0.5 ? -0.001 : 0.001;
                uint neighbor = LoogaNeighborSize(cell + float2(side, -0.001));
                if ((float)neighbor > patch.z)
                {
                    float step = (float)neighbor / 16;
                    cell.y = floor(cell.y / step + 0.0001) * step;
                }
            }
            if (grid.y < 0.0001 || grid.y > 0.9999)
            {
                float side = grid.y < 0.5 ? -0.001 : 0.001;
                uint neighbor = LoogaNeighborSize(cell + float2(-0.001, side));
                if ((float)neighbor > patch.z)
                {
                    float step = (float)neighbor / 16;
                    cell.x = floor(cell.x / step + 0.0001) * step;
                }
            }
            return cell / _DrawPatchCount;
        }
        float Height(float2 uv)
        {
            float2 coordinate = (saturate(uv) * (_DrawHeightResolution - 1) + 0.5) / _DrawHeightResolution;
            return _ShadowHeight.SampleLevel(sampler_linear_clamp, coordinate, 0) * (65535.0 / 32766.0);
        }
        // Moves the caster of a directional light away from the light by the largest height difference between the
        // visible terrain and the caster terrain in the patch's split. Without it, a persistent split shadows the
        // visible terrain where the camera patch lies below the caster (dark spots on folds, such as road edges).
        float3 LiftCaster(float3 world, uint packed, float3 lightDirection)
        {
            float4 lift = _ShadowSplitLift[(packed >> 22) & 15u];
            float cameraDistance = distance(world, _ShadowSplitLift[LOOGA_LIFT_CAMERA].xyz);
            float height = max(lift.x, lift.z * cameraDistance) * _ShadowLiftScale.x + lift.y * _ShadowLiftScale.y;
            // A height difference h moves the receiver h * L.y deeper along the light.
            return world - lightDirection * (height * max(lightDirection.y, 0.05));
        }
        struct Attributes
        {
            float3 position : POSITION;
            UNITY_VERTEX_INPUT_INSTANCE_ID
        };
        struct Varyings { float4 position : SV_POSITION; float2 uv : TEXCOORD0; };
        // The surface point and normal of a patch vertex.
        void PatchSurface(float2 grid, uint packed, out float2 uv, out float3 world, out float3 normal)
        {
            uv = LoogaPatchUV(grid, packed);
            Tile tile = _DrawTiles[_ShadowTile];
            world = tile.origin.xyz + float3(uv.x * tile.size.x, Height(uv) * tile.size.y, uv.y * tile.size.z);
            world.y -= _LoogaShadowGroundLowering;
            float step = 1.0 / (_DrawHeightResolution - 1);
            float2 low = max(0, uv-step), high = min(1, uv+step);
            float dx = (Height(float2(high.x, uv.y))-Height(float2(low.x, uv.y))) * tile.size.y;
            float dz = (Height(float2(uv.x, high.y))-Height(float2(uv.x, low.y))) * tile.size.y;
            normal = normalize(float3(-dx/max(0.00001,(high.x-low.x)*tile.size.x),1,-dz/max(0.00001,(high.y-low.y)*tile.size.z)));
        }
        Varyings Vertex(Attributes input)
        {
            Varyings output = (Varyings)0;
            #if defined(DOTS_INSTANCING_ON)
            UNITY_SETUP_INSTANCE_ID(input);
            float3 world, normal;
            PatchSurface(input.position.xz, GetDOTSInstanceIndex(), output.uv, world, normal);
            #if defined(_CASTING_PUNCTUAL_LIGHT_SHADOW)
            float3 direction = normalize(_LightPosition-world);
            #else
            float3 direction = _LightDirection;
            world = LiftCaster(world, GetDOTSInstanceIndex(), direction);
            #endif
            output.position = TransformWorldToHClip(ApplyShadowBias(world, normal, direction));
            #if UNITY_REVERSED_Z
            output.position.z = min(output.position.z, output.position.w * UNITY_NEAR_CLIP_VALUE);
            #else
            output.position.z = max(output.position.z, output.position.w * UNITY_NEAR_CLIP_VALUE);
            #endif
            #endif
            // Without DOTS instancing (no BatchRendererGroup) the position stays zero, so nothing draws.
            return output;
        }
        ENDHLSL

        Pass
        {
            Name "ShadowCaster"
            Tags { "LightMode"="ShadowCaster" }
            ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #pragma multi_compile_vertex _ _CASTING_PUNCTUAL_LIGHT_SHADOW
            // Only tiles with holes use the clip variant. Without a clip the shadow pass needs no pixel work, so the
            // GPU keeps its fast depth-only path.
            #pragma multi_compile_fragment _ _ALPHATEST_ON
            half4 Fragment(Varyings input) : SV_Target
            {
                #if defined(_ALPHATEST_ON)
                clip(_ShadowHoles.SampleLevel(sampler_point_clamp, saturate(input.uv), 0)-0.5);
                #endif
                return 0;
            }
            ENDHLSL
        }
        // Looga Shadows page writes (LoogaShadowPageWrite.hlsl): the ShadowCaster pass into the shadow pages.
        Pass
        {
            Name "LoogaShadowPages"
            Tags { "LightMode"="LoogaShadowPages" }
            ZWrite Off ZTest Always ColorMask 0
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex PageWriteVertex
            #pragma fragment PageWriteFragment
            #pragma multi_compile_fragment _ _ALPHATEST_ON
            #include "Packages/com.loogasoft.loogagraphicspro/Shadows/Runtime/Shaders/LoogaShadowPageWrite.hlsl"
            struct PageWriteVaryings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                nointerpolation uint pageLevel : TEXCOORD1;
            };
            // Vertex, with the page level of the patch. A patch has its level in other bits than an instance.
            PageWriteVaryings PageWriteVertex(Attributes input)
            {
                PageWriteVaryings output = (PageWriteVaryings)0;
                #if defined(DOTS_INSTANCING_ON)
                DEFAULT_UNITY_SETUP_INSTANCE_ID(input);
                SetupDOTSVisibleInstancingData();
                uint packed = GetDOTSInstanceIndex();
                LoogaPageWriteSetLevel(_LoogaPageWriteLevelBits != 0 ? packed >> 26 : (uint)_LoogaPageWriteLevel);
                float3 world, normal;
                PatchSurface(input.position.xz, packed, output.uv, world, normal);
                world = LiftCaster(world, packed, _LightDirection);
                output.position = ApplyShadowClamping(TransformWorldToHClip(ApplyShadowBias(world, normal, _LightDirection)));
                output.pageLevel = LoogaPageWriteLevel;
                #endif
                return output;
            }
            half4 PageWriteFragment(PageWriteVaryings input) : SV_Target
            {
                LoogaPageWriteSetLevel(input.pageLevel);
                float bias = LoogaShadowPageWriteBias(input.position.z);
                #if defined(_ALPHATEST_ON)
                clip(_ShadowHoles.SampleLevel(sampler_point_clamp, saturate(input.uv), 0)-0.5);
                #endif
                LoogaShadowPageWrite(input.position, bias);
                return 0;
            }
            ENDHLSL
        }
    }
}
