// Draws the previews of the stamp inspectors (StampPreview.cs). The falloff and the noise come from the shaders of the
// stamps, so a preview shows the same pattern as the terrain.
Shader "Hidden/Looga/Stamp Preview"
{
    Properties
    {
        _MainTex ("Texture", 2D) = "white" {}
    }
    SubShader
    {
        Cull Off
        ZWrite Off
        ZTest Always
        Blend SrcAlpha OneMinusSrcAlpha

        Pass
        {
            HLSLPROGRAM
            #pragma target 4.5
            #pragma vertex Vertex
            #pragma fragment Fragment
            #include "UnityCG.cginc"
            #include "Packages/com.loogasoft.loogaterrain/Runtime/Stamps/Shaders/StampFilters.hlsl"

            // Values must agree with Mode in StampPreview.cs.
            #define MODE_FALLOFF 0
            #define MODE_EDGE 1
            #define MODE_NOISE 2
            #define MODE_WEIGHT_NOISE 3
            #define MODE_RANGE 4
            #define MODE_HEIGHT 5
            #define MODE_VARIATION 6
            #define MODE_HARDNESS 7

            sampler2D _GUIClipTexture;
            float4x4 unity_GUIClipTextureMatrix;

            int _PreviewMode;
            // Size of the preview in pixels.
            float2 _PreviewPixels;
            // World XZ of a preview position: origin + x * right + y * up.
            float2 _PreviewOrigin;
            float2 _PreviewRight;
            float2 _PreviewUp;
            // x = value at the left side, y = value at the right side. Noise: the values of black and white.
            float2 _PreviewSpan;
            float2 _PreviewRange;
            float2 _PreviewSmoothness;
            Texture2D<float4> _PreviewHeight;
            float _PreviewPower;
            float2 _PreviewTilt;
            // Drop at weight 0 of a stamp that sinks, in stamp heights. 0 = the falloff is a weight.
            float _PreviewSink;
            float _PreviewSize;
            float _PreviewContrast;
            float _PreviewSeed;
            float _PreviewWorldHeight;

            struct Varyings
            {
                float4 position : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 clipUv : TEXCOORD1;
            };

            Varyings Vertex(float4 position : POSITION, float2 uv : TEXCOORD0)
            {
                Varyings output;
                output.position = UnityObjectToClipPos(position);
                output.uv = uv;
                output.clipUv = mul(unity_GUIClipTextureMatrix, float4(UnityObjectToViewPos(position).xy, 0, 1)).xy;
                return output;
            }

            FalloffInput PreviewPosition(float2 uv)
            {
                FalloffInput position;
                position.tileUv = uv;
                position.stampUv = uv;
                position.stampUvDx = float2(1 / _PreviewPixels.x, 0);
                position.stampUvDy = float2(0, 1 / _PreviewPixels.y);
                position.worldNoiseUv = (_PreviewOrigin + uv.x * _PreviewRight + uv.y * _PreviewUp) / LOOGA_NOISE_UNIT;
                return position;
            }

            // The area falloff with the distance to the edge in place of a distance field.
            float EdgeFalloff(FalloffInput position, float distance)
            {
                float falloff = EaseFalloff(AreaWeight(distance, _AreaRange));
                if (_NoiseType == LOOGA_NOISE_FBM)
                {
                    float noise = NoiseValue(position.worldNoiseUv, _NoiseParams) * (1 - falloff);
                    falloff = EaseFalloff(AreaWeight(distance, _AreaRange - noise));
                }
                return falloff;
            }

            float HeightAt(float2 uv)
            {
                float2 size;
                _PreviewHeight.GetDimensions(size.x, size.y);
                float mip = max(0, log2(size.x / _PreviewPixels.x));
                float height = _PreviewHeight.SampleLevel(looga_linear_clamp_sampler, uv, mip).r;
                height = pow(max(height, 0.0), _PreviewPower);
                float2 tilt = (uv * 2 - 1) * _PreviewTilt;
                height += tilt.x + tilt.y;
                FalloffInput position = PreviewPosition(uv);
                if (_PreviewSink > 0)
                {
                    height = max(0, height - _PreviewSink * (1 - SinkFalloff(position)));
                }
                else
                {
                    height *= StampFalloff(position);
                }
                return height;
            }

            // Light from the top left, so the shape reads as a relief.
            float HeightShade(float2 uv)
            {
                const float relief = 0.35;
                float2 pixel = 1 / _PreviewPixels;
                float height = HeightAt(uv);
                float2 slope = float2(HeightAt(uv + float2(pixel.x, 0)) - HeightAt(uv - float2(pixel.x, 0)),
                    HeightAt(uv + float2(0, pixel.y)) - HeightAt(uv - float2(0, pixel.y))) * 0.5 * _PreviewPixels * relief;
                float3 normal = normalize(float3(-slope, 1));
                float light = saturate(dot(normal, normalize(float3(-1, 1, 1.4))));
                return light * lerp(0.55, 1.05, saturate(height));
            }

            // The noise of LoogaTalus.compute and LoogaContact.compute.
            float VariationHash(float2 p)
            {
                float3 p3 = frac(float3(p.xyx) * 0.1031);
                p3 += dot(p3, p3.yzx + 33.33);
                return frac((p3.x + p3.y) * p3.z);
            }

            float VariationNoise(float2 p)
            {
                float2 i = floor(p);
                float2 f = frac(p);
                f = f * f * (3.0 - 2.0 * f);
                return lerp(lerp(VariationHash(i), VariationHash(i + float2(1, 0)), f.x),
                    lerp(VariationHash(i + float2(0, 1)), VariationHash(i + float2(1, 1)), f.x), f.y);
            }

            float Variation(float2 world)
            {
                return VariationNoise(world / _PreviewSize) * 0.65 + VariationNoise(world / (_PreviewSize * 0.37) + 17.3) * 0.35;
            }

            // The rock hardness of LoogaErosion.compute.
            float HardnessHash(int3 p)
            {
                uint3 v = uint3(p) * 1664525u + 1013904223u;
                v.x += v.y * v.z;
                v.y += v.z * v.x;
                v.z += v.x * v.y;
                v ^= v >> 16u;
                v.x += v.y * v.z;
                v.y += v.z * v.x;
                v.z += v.x * v.y;
                return float(v.x) * (1.0 / 4294967296.0);
            }

            float HardnessNoise(float3 p)
            {
                float3 cell = floor(p);
                float3 f = p - cell;
                f = f * f * (3 - 2 * f);
                int3 c = (int3)cell;
                float x00 = lerp(HardnessHash(c), HardnessHash(c + int3(1, 0, 0)), f.x);
                float x10 = lerp(HardnessHash(c + int3(0, 1, 0)), HardnessHash(c + int3(1, 1, 0)), f.x);
                float x01 = lerp(HardnessHash(c + int3(0, 0, 1)), HardnessHash(c + int3(1, 0, 1)), f.x);
                float x11 = lerp(HardnessHash(c + int3(0, 1, 1)), HardnessHash(c + int3(1, 1, 1)), f.x);
                return lerp(lerp(x00, x10, f.y), lerp(x01, x11, f.y), f.z);
            }

            float Hardness(float3 world)
            {
                float3 p = world / _PreviewSize + _PreviewSeed * 17.31;
                float sum = 0;
                float amplitude = 0.5;
                float total = 0;
                for (int octave = 0; octave < 4; octave++)
                {
                    sum += HardnessNoise(p) * amplitude;
                    total += amplitude;
                    p = p * 2.03 + 11.7;
                    amplitude *= 0.5;
                }
                return saturate((sum / total - 0.5) * _PreviewContrast + 0.5);
            }

            float4 Fragment(Varyings input) : SV_Target
            {
                FalloffInput position = PreviewPosition(input.uv);
                float2 world = position.worldNoiseUv * LOOGA_NOISE_UNIT;
                float value = 0;
                if (_PreviewMode == MODE_FALLOFF)
                {
                    value = StampFalloff(position);
                }
                else if (_PreviewMode == MODE_EDGE)
                {
                    value = EdgeFalloff(position, lerp(_PreviewSpan.x, _PreviewSpan.y, input.uv.x));
                }
                else if (_PreviewMode == MODE_NOISE)
                {
                    float noise = TypedNoiseValue(_NoiseType, position.worldNoiseUv, _NoiseParams);
                    value = (noise - _PreviewSpan.x) / max(0.00001, _PreviewSpan.y - _PreviewSpan.x);
                }
                else if (_PreviewMode == MODE_WEIGHT_NOISE)
                {
                    value = FilterWeightNoise(position);
                }
                else if (_PreviewMode == MODE_RANGE)
                {
                    float filtered = lerp(_PreviewSpan.x, _PreviewSpan.y, input.uv.x);
                    if (_NoiseType == LOOGA_NOISE_FBM)
                    {
                        filtered += NoiseValue(position.worldNoiseUv, _NoiseParams);
                    }
                    value = lerp(1, RangeWeight(_PreviewRange, _PreviewSmoothness, filtered), _Weight);
                }
                else if (_PreviewMode == MODE_HEIGHT)
                {
                    value = HeightShade(input.uv);
                }
                else if (_PreviewMode == MODE_VARIATION)
                {
                    value = Variation(world);
                }
                else if (_PreviewMode == MODE_HARDNESS)
                {
                    value = Hardness(float3(world.x, _PreviewWorldHeight, world.y));
                }
                return float4(saturate(value).xxx, tex2D(_GUIClipTexture, input.clipUv).a);
            }
            ENDHLSL
        }
    }
}
