Shader "Hidden/Looga/Terrain/VirtualTextureFeedback"
{
    SubShader
    {
        Tags { "RenderPipeline"="UniversalPipeline" }
        Pass
        {
            // Unity reverses the depth test and the depth clear value on reversed-Z platforms.
            Cull Off ZWrite On ZTest LEqual
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #define UNITY_INDIRECT_DRAW_ARGS IndirectDrawIndexedArgs
            #include "UnityIndirect.cginc"
            #include "../TerrainGeometry.hlsl"
            #include "VirtualTextureSampling.hlsl"
            float4x4 _LoogaVTViewProjection;
            uint _LoogaVTTile;
            float _LoogaVTDerivativeScale;
            // Camera of the feedback: xyz position, w size of one full-resolution pixel at unit depth (0 =
            // orthographic). Right, up and forward are unit world axes.
            float4 _LoogaVTCameraPosition;
            float4 _LoogaVTCameraRight;
            float4 _LoogaVTCameraUp;
            float4 _LoogaVTCameraForward;
            // Largest texel size in metres of the page that a directly shaded pixel requests. 0 = no page.
            float _LoogaVTDirectPageTexel;
            // xy: the page grid place of the tile minus the camera page (pages of the finest close level). z: changes
            // between 0 and 1 with the feedback round. w: 1 when the near pixels request close pages.
            float4 _LoogaVTCloseCamera;
            // The farthest depth of each texel of the view (InstanceOcclusion), its view projection and size (0: none).
            Texture2D<float> _LoogaVTViewDepth;
            float4x4 _LoogaVTViewDepthProjection;
            float4 _LoogaVTViewDepthSize;
            struct Varyings { float4 position : SV_POSITION; float2 uv : TEXCOORD0; float3 positionWS : TEXCOORD1; };
            Varyings Vertex(float3 position : POSITION, uint instance : SV_InstanceID)
            {
                InitIndirectDrawArgs(0);
                Varyings output;
                output.uv = LoogaPatchUV(position.xz, GetIndirectInstanceID(instance));
                output.positionWS = LoogaPosition(output.uv);
                output.position = mul(_LoogaVTViewProjection, float4(output.positionWS, 1));
                return output;
            }
            // Tile UV derivatives of one full-resolution screen pixel: the ray of the next pixel meets the tangent
            // plane of the terrain. The screen derivatives of the low-resolution feedback span several screen pixels
            // and overestimate the footprint toward the horizon, so they requested a coarser mip than the reads use.
            void GetPixelFootprint(float3 positionWS, float3 normalWS, out float2 uvDx, out float2 uvDy)
            {
                float3 toPoint = positionWS - _LoogaVTCameraPosition.xyz;
                float depth = max(dot(toPoint, _LoogaVTCameraForward.xyz), 1e-4);
                float3 direction = toPoint / depth;
                float facing = dot(normalWS, direction);
                facing = facing < 0 ? min(facing, -1e-3) : max(facing, 1e-3);
                float3 right = _LoogaVTCameraRight.xyz * _LoogaVTCameraPosition.w;
                float3 up = _LoogaVTCameraUp.xyz * _LoogaVTCameraPosition.w;
                float3 dx = depth * (right - direction * dot(normalWS, right) / facing);
                float3 dy = depth * (up - direction * dot(normalWS, up) / facing);
                uvDx = dx.xz / _LoogaSize.xz;
                uvDy = dy.xz / _LoogaSize.xz;
            }
            // True when everything that the view shows here is clearly in front of the ground.
            bool IsHidden(float3 positionWS)
            {
                #if UNITY_REVERSED_Z
                    if (_LoogaVTViewDepthSize.x < 1 || _LoogaVTCameraPosition.w <= 0) return false;
                    float4 clip = mul(_LoogaVTViewDepthProjection, float4(positionWS, 1));
                    float3 ndc = clip.xyz / max(clip.w, 1e-4);
                    float2 uv = ndc.xy * 0.5 + 0.5;
                    #if UNITY_UV_STARTS_AT_TOP
                        uv.y = 1 - uv.y;
                    #endif
                    int2 texel = clamp((int2)(uv * _LoogaVTViewDepthSize.xy), 0, (int2)_LoogaVTViewDepthSize.xy - 1);
                    // Reversed depth is about near / distance: 3 % behind the farthest visible surface.
                    return clip.w > 0 && ndc.z < _LoogaVTViewDepth.Load(int3(texel, 0)) * 0.97;
                #else
                    return false;
                #endif
            }

            // The feedback value of the close page of a pixel: its place relative to the camera page
            // (CloseGroundPages.AddRequest). 0 outside the window around the camera.
            float2 CloseFeedback(float2 uv, float closeMip)
            {
                uint level = (uint)-floor(closeMip);
                int shift = LOOGA_VT_CLOSE_LEVELS - (int)level;
                int2 page = (int2)(clamp(uv, 0, 0.99999994) * ((uint)_LoogaVTInfo.y << level));
                int2 place = page + ((int2)_LoogaVTCloseCamera.xy >> shift) + LOOGA_VT_CLOSE_WINDOW / 2;
                if (any(place < 0) || any(place >= LOOGA_VT_CLOSE_WINDOW)) return 0;

                uint value = (level - 1u) << (2 * LOOGA_VT_CLOSE_WINDOW_SHIFT) |
                    (uint)place.y << LOOGA_VT_CLOSE_WINDOW_SHIFT | (uint)place.x;
                return float2(value + 1u, 1);
            }

            float2 Fragment(Varyings input) : SV_Target
            {
                LoogaClipHoles(input.uv);
                // The screen derivatives are read before any branch.
                float2 uvDx = ddx(input.uv) * _LoogaVTDerivativeScale;
                float2 uvDy = ddy(input.uv) * _LoogaVTDerivativeScale;
                float3 normalWS = LoogaNormal(input.uv);
                float screenMip = LoogaVTMipGrad(uvDx, uvDy);
                // The reads use the derivatives of the drawn triangles, which can differ from the smooth terrain
                // plane on coarse patches. The finer of both mips is requested.
                float footprintMip = screenMip;
                float closeMip = LoogaVTCloseMip(uvDx, uvDy);
                if (_LoogaVTCameraPosition.w > 0)
                {
                    GetPixelFootprint(input.positionWS, normalWS, uvDx, uvDy);
                    footprintMip = LoogaVTMipGrad(uvDx, uvDy);
                    closeMip = min(closeMip, LoogaVTCloseMip(uvDx, uvDy));
                }
                // Close, steep and very oblique pixels shade directly. The terrain needs no page for them, but other
                // readers of the cache (the ground color of vegetation) do: these pixels request one coarse page.
                bool direct = !LoogaVTCanCacheGrad(uvDx, uvDy) || (_LoogaVTSampling.y > 0 && normalWS.y < _LoogaVTSampling.y);
                if (direct && _LoogaVTCloseCamera.w > 0.5)
                {
                    // The close pages, in half of the pixels: the other half requests the coarse page below. The halves
                    // change places in each round.
                    uint2 pixel = (uint2)input.position.xy;
                    bool other = ((pixel.x + pixel.y + (uint)_LoogaVTCloseCamera.z) & 1u) != 0u;
                    direct = closeMip < 0;
                    if (direct && !other && closeMip >= -(float)LOOGA_VT_CLOSE_LEVELS)
                    {
                        return IsHidden(input.positionWS) ? 0 : CloseFeedback(input.uv, closeMip);
                    }
                }
                if (direct && _LoogaVTDirectPageTexel <= 0) return 0;
                uint mip = (uint)floor(min(screenMip, footprintMip));
                if (direct)
                {
                    // The coarsest mip whose texel is not larger than the setting.
                    float directMip = floor(log2(max(_LoogaVTDirectPageTexel * _LoogaVTInfo.x / _LoogaSize.x, 1)) + 0.001);
                    mip = (uint)min(max((float)mip, directMip), _LoogaVTInfo.z);
                }
                uint width = (uint)_LoogaVTInfo.y >> mip;
                uint2 page = (uint2)(clamp(input.uv, 0, 0.99999994) * width);
                return float2(LoogaVTPageIndex(page, mip) + 1, _LoogaVTTile);
            }
            ENDHLSL
        }
    }
}
