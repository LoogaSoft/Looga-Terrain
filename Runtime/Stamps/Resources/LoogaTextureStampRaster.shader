// Looga Stamps texture passes. A texture pass goes from one pair of tile textures into another: the layer map holds the
// four strongest layers (layer index / 32), the weight map their weights. Both are 8 bits for each channel. The outer
// texels of the maps are on the tile edge, so each texel has an exact tile position (TileGrid.hlsl).
Shader "Hidden/Looga/TextureStampRaster"
{
    SubShader
    {
        ZTest Always
        ZWrite Off
        Cull Off

        CGINCLUDE
        #include "UnityCG.cginc"
        #include "../Shaders/StampFilters.hlsl"

        float2 _AlphamapSize;
        float _Layer;

        struct VertexInput
        {
            float4 vertex : POSITION;
            float2 uv : TEXCOORD0;
        };

        struct FragmentInput
        {
            float4 vertex : SV_POSITION;
            float2 uv : TEXCOORD0;
        };

        FragmentInput vert(VertexInput input)
        {
            FragmentInput output;
            output.vertex = UnityObjectToClipPos(input.vertex);
            output.uv = input.uv;
            return output;
        }

        LayerOutput AddLayer(FragmentInput input, float weight)
        {
            int3 texel = int3(input.vertex.xy, 0);
            return InsertLayer(weight, _Layer, _WeightMap.Load(texel), round(_LayerMap.Load(texel) * LAYER_INDEX_SCALE));
        }

        float2 TilePosition(FragmentInput input)
        {
            return GridPosition(floor(input.vertex.xy), _AlphamapSize);
        }
        ENDCG

        // Pass 0: texture stamp.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0

            LayerOutput frag(FragmentInput input)
            {
                return AddLayer(input, saturate(FilterWeight(StampPosition(TilePosition(input)))));
            }
            ENDCG
        }

        // Pass 1: path texture. The weight comes from the distance outside the path width.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0

            // x = distance outside the path width in metres, y = height.
            Texture2D<float4> _PathDistance;
            float _PathTextureWidth;
            float _PathTextureSmoothness;
            float _PathTextureWeight;

            LayerOutput frag(FragmentInput input)
            {
                float distance = _PathDistance.SampleLevel(looga_linear_clamp_sampler,
                    GridUv(_PathDistance, TilePosition(input)), 0).x;
                float fade = saturate((distance - _PathTextureWidth) / max(0.001, _PathTextureSmoothness));
                return AddLayer(input, (1 - fade) * _PathTextureWeight);
            }
            ENDCG
        }
    }
}
