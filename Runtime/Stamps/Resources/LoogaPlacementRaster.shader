// Looga Stamps placement passes. Pass 0 adds one clear stamp to the clear map of a tile. Pass 1 writes the object
// candidates of one object stamp into three half-float targets. Pass 2 writes the detail weights of one detail stamp. Pass
// 3 adds one path clear to the path mask. Pass 4 keeps the larger of two detail layers. Pass 5 lowers a detail layer where
// a displacing stamp paints. The texel centres of the clear map, the path mask and the detail layers are at tile position
// (i + 0.5) / size, so the UV of a pass is the tile position.
Shader "Hidden/Looga/PlacementRaster"
{
    SubShader
    {
        ZTest Always
        ZWrite Off
        Cull Off

        CGINCLUDE
        #include "UnityCG.cginc"
        #include "../Shaders/StampFilters.hlsl"

        Texture2D<float4> _MainTex;
        // Clear map: sum of the weights of the clears that come after the stamp. Black: no clear.
        Texture2D<float4> _ClearMask;
        // Path clears: x objects, y details. Black: no clear.
        Texture2D<float4> _PathMask;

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

        float2 PathMask(float2 tilePosition)
        {
            return 1 - _PathMask.SampleLevel(looga_linear_clamp_sampler, tilePosition, 0).xy;
        }

        // The weight that the clears after the stamp keep.
        float KeptByClears(float2 tilePosition)
        {
            return 1 - _ClearMask.SampleLevel(looga_linear_clamp_sampler, tilePosition, 0).x;
        }
        ENDCG

        // Pass 0: clear stamp. The source is the previous clear map.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0

            float frag(FragmentInput input) : SV_Target
            {
                float weight = saturate(FilterWeight(StampPosition(input.uv))) * TextureMask(input.uv);
                return _MainTex.Load(int3(input.vertex.xy, 0)).x + weight;
            }
            ENDCG
        }

        // Pass 1: object candidates. Each target texel is one candidate: one for each world cell of a window.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0

            // Values must agree with PlacementEvaluator.PrototypeData.
            #define LOOGA_PROTOTYPE_DENSITY_BY_WEIGHT 1
            #define LOOGA_PROTOTYPE_DISABLED 2
            #define LOOGA_PROTOTYPE_LAY 4
            // Agrees with PlacementEvaluator.HeightSteps.
            #define LOOGA_HEIGHT_STEPS 1024.0

            struct PrototypeData
            {
                float weight;
                float2 weightRange;
                float2 rotationX;
                float2 rotationY;
                float2 rotationZ;
                float2 scaleX;
                float2 scaleY;
                float2 scaleZ;
                int scaleLock;
                int rotationLock;
                // 0 upright, 1 along the ground normal.
                float slopeAlignment;
                float2 sink;
                float scaleAtBoundaries;
                float groundFit;
                // Base radius in prefab units. 0 turns the ground fit off.
                float groundRadius;
                // Lay On Ground: centre XZ and half size XZ, the height of the underside, and the largest unevenness.
                float4 layArea;
                float layUnderside;
                float layUnevenness;
                int flags;
            };

            // 1: the placements float on the water of the water filter (PlacementSurface.Water).
            int _FloatsOnWater;
            StructuredBuffer<PrototypeData> _Prototypes;
            int _PrototypeCount;
            float _TotalWeights;
            // The cell window (PlacementEvaluator.CellWindow): first cell, cells in a row, cell count, cell size in metres.
            int _CellX;
            int _CellZ;
            int _CellsAcross;
            int _CellCount;
            float _CellSize;
            // First candidate row of this pass, and the rows of the target.
            int _FirstRow;
            float _PassRows;
            // World rectangle of the tile: x min, z min, x max, z max.
            float4 _TileRect;
            float _Looseness;
            int _CellSeed;
            // Rank map transform of the seed (PlacementRanks.Transform).
            int _RankOffsetX;
            int _RankOffsetZ;
            int _RankSymmetry;
            // R16 ranks, 256 x 256 (PlacementRanks.Size).
            Texture2D<float> _RankMap;

            struct CandidateOutput
            {
                float4 positionWeight : SV_Target0;
                float4 rotation : SV_Target1;
                float4 scaleIndex : SV_Target2;
            };

            // PCG4D hash (Jarzynski and Olano 2020).
            uint4 Pcg4d(uint4 v)
            {
                v = v * 1664525u + 1013904223u;
                v.x += v.y * v.w;
                v.y += v.z * v.x;
                v.z += v.x * v.y;
                v.w += v.y * v.z;
                v ^= v >> 16u;
                v.x += v.y * v.w;
                v.y += v.z * v.x;
                v.z += v.x * v.y;
                v.w += v.y * v.z;
                return v;
            }

            // Four random values 0..1 of a world cell, as the PCG point seed: they depend only on the cell, the stamp
            // seed and the stream, so an edit elsewhere does not change them.
            float4 CellRandom(int2 cell, uint stream)
            {
                uint4 bits = Pcg4d(uint4(asuint(cell.x), asuint(cell.y), asuint(_CellSeed), stream));
                return float4(bits >> 8) * (1.0 / 16777216.0);
            }

            // Rank of a world cell, 0..1. The weight keeps the cell when it reaches the rank.
            float CellRank(int2 cell)
            {
                int2 texel = cell;
                if (_RankSymmetry & 1)
                {
                    texel = texel.yx;
                }
                if (_RankSymmetry & 2)
                {
                    texel.x = -texel.x;
                }
                if (_RankSymmetry & 4)
                {
                    texel.y = -texel.y;
                }
                texel = (texel + int2(_RankOffsetX, _RankOffsetZ)) & 255;
                return (round(_RankMap.Load(int3(texel, 0)) * 65535.0) + 0.5) / 65536.0;
            }

            float4 EulerToQuaternion(float3 euler)
            {
                float3 c = cos(euler * 0.5);
                float3 s = sin(euler * 0.5);
                return float4(s.x * c.y * c.z - c.x * s.y * s.z,
                    c.x * s.y * c.z + s.x * c.y * s.z,
                    c.x * c.y * s.z - s.x * s.y * c.z,
                    c.x * c.y * c.z + s.x * s.y * s.z);
            }

            // The turn from upright toward a normal, by a share of the angle between them.
            float4 AlignToNormal(float3 normal, float share)
            {
                float2 axis = float2(normal.z, -normal.x);
                float steepness = length(axis);
                if (steepness < 1e-5) return float4(0, 0, 0, 1);
                float halfAngle = atan2(steepness, normal.y) * share * 0.5;
                axis *= sin(halfAngle) / steepness;
                return float4(axis.x, 0, axis.y, cos(halfAngle));
            }

            float4 MultiplyQuaternions(float4 q1, float4 q2)
            {
                return float4(q2.xyz * q1.w + q1.xyz * q2.w + cross(q1.xyz, q2.xyz), q1.w * q2.w - dot(q1.xyz, q2.xyz));
            }

            // Lays an object on the plane that fits the ground under its whole area best (least squares over 9 x 3 points).
            // height: ground height for the pivot in heightmap units, without the sink. tilt: from upright to the plane.
            // Returns false when the ground is too uneven, or when the object crosses the tile edge.
            bool LayOnGround(PrototypeData prototype, float2 uv, float yaw, float3 scale, out float height, out float4 tilt)
            {
                float2 right, forward;
                sincos(yaw, forward.x, forward.y);
                right = float2(forward.y, -forward.x);
                float2 centre = prototype.layArea.xy * scale.xz;
                float2 halfSize = prototype.layArea.zw * scale.xz;
                bool alongX = halfSize.x > halfSize.y;
                float grounds[27];
                float mean = 0;
                float2 slope = 0;
                bool inside = true;
                int i;
                [unroll]
                for (i = 0; i < 27; ++i)
                {
                    float2 grid = float2((i / 9) - 1, (i % 9) * 0.25 - 1);
                    grid = alongX ? grid.yx : grid;
                    float2 local = centre + grid * halfSize;
                    float2 at = uv + (right * local.x + forward * local.y) / _TerrainSizeXZ;
                    inside = inside && all(at >= 0) && all(at <= 1);
                    float ground = GroundHeight(at) * _RealHeight;
                    grounds[i] = ground;
                    mean += ground;
                    slope += grid * ground;
                }
                mean /= 27;
                // Sums of the squares of the grid values: 9 x 2 across, 3 x 3.75 along.
                float2 squares = alongX ? float2(11.25, 18) : float2(18, 11.25);
                slope /= squares;
                float uneven = 0;
                [unroll]
                for (i = 0; i < 27; ++i)
                {
                    float2 grid = float2((i / 9) - 1, (i % 9) * 0.25 - 1);
                    grid = alongX ? grid.yx : grid;
                    uneven = max(uneven, abs(grounds[i] - mean - dot(slope, grid)));
                }
                slope /= halfSize;
                float2 gradient = right * slope.x + forward * slope.y;
                float3 up = normalize(float3(-gradient.x, 1, -gradient.y));
                tilt = normalize(float4(up.z, 0, -up.x, 1 + up.y));
                height = (mean - dot(slope, centre) - prototype.layUnderside * scale.y / up.y) / _RealHeight;
                return inside && (prototype.layUnevenness <= 0 || uneven <= prototype.layUnevenness);
            }

            CandidateOutput frag(FragmentInput input)
            {
                // One candidate in each world cell of the window, in row order. Only the tile whose half-open
                // rectangle holds the candidate keeps it.
                uint column = (uint)(input.uv.x * 512);
                uint candidate = ((uint)_FirstRow + (uint)(input.uv.y * _PassRows)) * 512 + column;
                int2 cell = int2(_CellX + (int)(candidate % (uint)_CellsAcross),
                    _CellZ + (int)(candidate / (uint)_CellsAcross));
                float2 fraction = 0.5 + (CellRandom(cell, 0).xy - 0.5) * _Looseness;
                float2 world = (float2(cell) + fraction) * _CellSize;
                float2 uv = (world - _TileRect.xy) / (_TileRect.zw - _TileRect.xy);
                bool outside = candidate >= (uint)_CellCount || any(world < _TileRect.xy) || any(world >= _TileRect.zw);

                float height = GroundHeight(uv);
                float w = FilterWeight(StampPosition(uv)) * TextureMask(uv) * PathMask(uv).x;
                if (outside || w < CellRank(cell))
                {
                    w = -1;
                }
                // The clears apply after the spawn test. They remove the candidate only when their sum reaches 1.
                w *= KeptByClears(uv);
                if (_FloatsOnWater)
                {
                    // Floating objects: upright on the water level, and only over water.
                    float2 water = _WaterField.SampleLevel(looga_linear_clamp_sampler, GridUv(_WaterField, uv), 0).xy;
                    float waterHeight = (water.y - _WaterTerrainHeight) / _WaterRealHeight;
                    if (water.x >= 0 || height >= waterHeight)
                    {
                        w = -1;
                    }
                    height = waterHeight;
                }

                CandidateOutput output = (CandidateOutput)0;
                if (w > 0)
                {
                    float4 randomValues = CellRandom(cell, 1);
                    // Weighted pick. Disabled prototypes are skipped, but their weights count in the total.
                    float pick = randomValues.x * _TotalWeights;
                    float sum = 0;
                    int index = 0;
                    for (int i = 0; i < _PrototypeCount; ++i)
                    {
                        if (_Prototypes[i].flags & LOOGA_PROTOTYPE_DISABLED) continue;
                        sum += 1 + _Prototypes[i].weight;
                        index = i;
                        if (sum >= pick) break;
                    }
                    PrototypeData prototype = _Prototypes[index];
                    if (prototype.flags & LOOGA_PROTOTYPE_DISABLED)
                    {
                        w = -1;
                    }
                    else if (prototype.flags & LOOGA_PROTOTYPE_DENSITY_BY_WEIGHT)
                    {
                        w = w > 0.5 ? (w - 0.5) * 2 : -1;
                    }
                    if (prototype.weightRange.y > 0 && (w < prototype.weightRange.x || w > prototype.weightRange.y))
                    {
                        w = -1;
                    }
                    if (w > 0)
                    {
                        float scaleByWeight = lerp(prototype.scaleAtBoundaries, 1, saturate(w / 3));
                        float rotationX = lerp(prototype.rotationX.x, prototype.rotationX.y, randomValues.y);
                        float rotationY = lerp(prototype.rotationY.x, prototype.rotationY.y, randomValues.z);
                        float rotationZ = lerp(prototype.rotationZ.x, prototype.rotationZ.y, randomValues.w);

                        randomValues = CellRandom(cell, 2);
                        float scaleX = lerp(prototype.scaleX.x, prototype.scaleX.y, randomValues.y);
                        float scaleY = lerp(prototype.scaleY.x, prototype.scaleY.y, randomValues.z);
                        float scaleZ = lerp(prototype.scaleZ.x, prototype.scaleZ.y, randomValues.w);
                        float sink = lerp(prototype.sink.x, prototype.sink.y, randomValues.x) / _RealHeight;
                        height -= sink;

                        // Locks: 1 xy, 2 xz, 3 yz, 4 xyz.
                        if (prototype.rotationLock == 1)
                        {
                            rotationY = rotationX;
                        }
                        else if (prototype.rotationLock == 2)
                        {
                            rotationZ = rotationX;
                        }
                        else if (prototype.rotationLock == 3)
                        {
                            rotationZ = rotationY;
                        }
                        else if (prototype.rotationLock == 4)
                        {
                            rotationY = rotationX;
                            rotationZ = rotationX;
                        }
                        if (prototype.scaleLock == 1)
                        {
                            scaleY = scaleX;
                        }
                        else if (prototype.scaleLock == 2)
                        {
                            scaleZ = scaleX;
                        }
                        else if (prototype.scaleLock == 3)
                        {
                            scaleZ = scaleY;
                        }
                        else if (prototype.scaleLock == 4)
                        {
                            scaleY = scaleX;
                            scaleZ = scaleX;
                        }

                        // Ground fit: the object sinks by a share of the drop to the lowest ground on two rings
                        // under its base, so a wide base meets a slope. Samples past the tile edge clamp to the edge.
                        if (!_FloatsOnWater && prototype.groundFit > 0 && prototype.groundRadius > 0)
                        {
                            float2 radius = prototype.groundRadius * max(scaleX, scaleZ) * scaleByWeight /
                                _TerrainSizeXZ;
                            float ground = GroundHeight(uv);
                            float lowest = ground;
                            [unroll]
                            for (int k = 0; k < 8; ++k)
                            {
                                float2 direction;
                                sincos(k * 0.7853982, direction.y, direction.x);
                                lowest = min(lowest, GroundHeight(uv + direction * radius));
                                lowest = min(lowest, GroundHeight(uv + direction * radius * 0.5));
                            }
                            height -= (ground - lowest) * prototype.groundFit;
                        }

                        float4 slopeRotation = _FloatsOnWater || prototype.slopeAlignment <= 0 ? float4(0, 0, 0, 1)
                            : AlignToNormal(GroundNormal(uv), prototype.slopeAlignment);
                        if (!_FloatsOnWater && (prototype.flags & LOOGA_PROTOTYPE_LAY))
                        {
                            float layHeight;
                            if (!LayOnGround(prototype, uv, radians(rotationY), float3(scaleX, scaleY, scaleZ) * scaleByWeight,
                                layHeight, slopeRotation))
                            {
                                return (CandidateOutput)0;
                            }
                            height = layHeight - sink;
                        }
                        float3 rotation = float3(rotationX, rotationY, rotationZ);
                        rotation = radians(rotation);
                        output.rotation = MultiplyQuaternions(slopeRotation, EulerToQuaternion(rotation));
                        // The weight takes the part of the height that a half cannot hold (PlacementEvaluator.Unpack).
                        float steps = height * 2 * LOOGA_HEIGHT_STEPS;
                        // The position in the cell. The CPU adds the cell.
                        output.positionWeight.xz = fraction;
                        output.positionWeight.y = floor(steps) / LOOGA_HEIGHT_STEPS;
                        output.positionWeight.w = 1 + frac(steps);
                        output.scaleIndex.xyz = float3(scaleX, scaleY, scaleZ) * scaleByWeight;
                        output.scaleIndex.w = index;
                    }
                }
                return output;
            }
            ENDCG
        }

        // Pass 2: detail stamp. Each target texel is one detail texel. The R8 target stores the coverage weight.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0

            // Detail weights outside this range give 0.
            float2 _WeightRange;

            float frag(FragmentInput input) : SV_Target
            {
                float w = saturate(FilterWeight(StampPosition(input.uv))) * PathMask(input.uv).y * TextureMask(input.uv);
                if (w < _WeightRange.x || w > _WeightRange.y)
                {
                    w = 0;
                }
                w *= KeptByClears(input.uv);
                return saturate(w);
            }
            ENDCG
        }

        // Pass 3: path clear. The source is the previous mask. Each channel keeps the larger of its previous
        // value and 1 - smoothstep(width, width + smoothness, distance outside the path width).
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0

            // Path distance field: x = distance outside the path width, in metres.
            Texture2D<float4> _PathDistance;
            // Width and smoothness for each mask channel, in metres. A negative width keeps the channel.
            float2 _MaskWidth;
            float2 _MaskSmoothness;

            float2 frag(FragmentInput input) : SV_Target
            {
                float2 previous = _MainTex.Load(int3(input.vertex.xy, 0)).xy;
                float distance = _PathDistance.SampleLevel(looga_linear_clamp_sampler, GridUv(_PathDistance, input.uv), 0).x;
                float2 clear = 1 - smoothstep(_MaskWidth, _MaskWidth + max(_MaskSmoothness, 1e-4), distance);
                clear = max(previous, clear);
                return float2(_MaskWidth.x >= 0 ? clear.x : previous.x, _MaskWidth.y >= 0 ? clear.y : previous.y);
            }
            ENDCG
        }

        // Pass 4: the larger of two detail layers. The source is the first layer.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0

            Texture2D<float4> _Merge;

            float frag(FragmentInput input) : SV_Target
            {
                int3 texel = int3(input.vertex.xy, 0);
                return max(_MainTex.Load(texel).r, _Merge.Load(texel).r);
            }
            ENDCG
        }

        // Pass 5: a displaced detail layer. The source is the layer, _Merge the layer of the displacing stamp.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0

            Texture2D<float4> _Merge;
            float _Displacement;

            float frag(FragmentInput input) : SV_Target
            {
                int3 texel = int3(input.vertex.xy, 0);
                return _MainTex.Load(texel).r * (1 - _Displacement * _Merge.Load(texel).r);
            }
            ENDCG
        }
    }
}
