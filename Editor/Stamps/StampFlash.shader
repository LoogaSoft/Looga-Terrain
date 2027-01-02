// Draws the coverage of a falloff or a noise over the finished picture (StampFlash.cs). The depth of the picture gives the
// world position, and the shaders of the stamps give the weight there.
Shader "Hidden/Looga/Stamp Flash"
{
    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha, Zero One

        Pass
        {
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "UnityCG.cginc"
            #include "Packages/com.loogasoft.loogaterrain/Runtime/Stamps/Shaders/StampFilters.hlsl"

            // Values must agree with Mode in StampFlash.cs.
            #define MODE_FALLOFF 0
            #define MODE_WEIGHT_NOISE 1
            #define MODE_NOISE 2

            // Linear colors that the ground and the plants do not have.
            static const float3 WeightColor = float3(1.0, 0.02, 0.55);
            static const float3 UpColor = float3(1.0, 0.25, 0.0);
            static const float3 DownColor = float3(0.0, 0.2, 1.0);
            #define MOST_OPACITY 0.45
            // The fractal noise seldom comes near its limit, so half of the limit already gives the full color.
            #define NOISE_CONTRAST 2.0
            // The color of a noise stays clear up to this falloff weight, because edge noise works near the edge.
            #define NOISE_EDGE 0.25

            Texture2D<float> _FlashDepth;
            // Screen position, -1 to 1: x and y minimum, x and y maximum.
            float4 _FlashScreenRect;
            // Screen position and depth to the world position relative to the camera.
            float4x4 _FlashScreenToWorld;
            float3 _FlashCameraPosition;
            float _FlashOpacity;
            // -1 for a target that is upside down.
            float _FlashFlip;

            int _FlashMode;
            // World XZ of the piece: minimum and maximum.
            float4 _FlashRect;
            // World XZ of the terrain: position and size.
            float4 _FlashTileRect;
            int _FlashUseFalloff;
            int _FlashCutAtBox;
            // Distance field of a path, of pads or of water. Edge: x = distance with full weight, y = distance to no weight.
            int _FlashUseField;
            Texture2D<float4> _FlashField;
            float2 _FlashFieldEdge;
            int _FlashNoiseCount;
            float4 _FlashNoiseLevels[LOOGA_NOISE_LEVELS];
            int _FlashNoiseInStamp;
            float _FlashNoiseLimit;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 screen : TEXCOORD0;
            };

            Varyings Vertex(uint id : SV_VertexID)
            {
                // Two triangles: corners 0 1 2 and 3 2 1.
                uint corner = id < 3 ? id : 6 - id;
                float2 side = float2(corner & 1, corner >> 1);
                Varyings output;
                output.screen = lerp(_FlashScreenRect.xy, _FlashScreenRect.zw, side);
                output.position = float4(output.screen.x, output.screen.y * _FlashFlip, 0.5, 1);
                return output;
            }

            float2 WorldPosition(float2 screen)
            {
                uint2 size;
                _FlashDepth.GetDimensions(size.x, size.y);
                float2 uv = saturate(screen * 0.5 + 0.5);
                float depth = _FlashDepth.Load(int3(min((uint2)(uv * size), size - 1), 0));
                #if !defined(UNITY_REVERSED_Z)
                depth = lerp(UNITY_NEAR_CLIP_VALUE, 1, depth);
                #endif
                float4 world = mul(_FlashScreenToWorld, float4(screen, depth, 1));
                return world.xz / world.w + _FlashCameraPosition.xz;
            }

            float Coverage(FalloffInput position)
            {
                float coverage = _FlashUseFalloff ? saturate(FilterFalloff(position)) : 1;
                if (_FlashCutAtBox)
                {
                    coverage *= InsideStamp(position.stampUv) ? 1 : 0;
                }
                if (_FlashUseField)
                {
                    float field = _FlashField.SampleLevel(looga_linear_clamp_sampler, GridUv(_FlashField, position.tileUv), 0).r;
                    coverage *= 1 - saturate((field - _FlashFieldEdge.x) / max(0.001, _FlashFieldEdge.y));
                }
                return coverage;
            }

            float4 Fragment(Varyings input) : SV_Target
            {
                float2 world = WorldPosition(input.screen);
                // The next terrain draws its own border.
                if (any(world < _FlashRect.xy) || any(world >= _FlashRect.zw)) discard;

                FalloffInput position = StampPosition((world - _FlashTileRect.xy) / _FlashTileRect.zw);
                float coverage = Coverage(position);
                float3 color = WeightColor;
                if (_FlashMode == MODE_WEIGHT_NOISE)
                {
                    coverage *= saturate(FilterWeightNoise(position));
                }
                else if (_FlashMode == MODE_NOISE)
                {
                    float2 noiseUv = _FlashNoiseInStamp ? position.stampUv : position.worldNoiseUv;
                    float noise = 0;
                    LOOGA_ADD_NOISE(noise, noiseUv, _FlashNoiseCount, _FlashNoiseLevels, 0)
                    color = noise > 0 ? UpColor : DownColor;
                    coverage = saturate(coverage / NOISE_EDGE) * saturate(NOISE_CONTRAST * abs(noise) / _FlashNoiseLimit);
                }
                return float4(color, coverage * _FlashOpacity * MOST_OPACITY);
            }
            ENDHLSL
        }
    }
}
