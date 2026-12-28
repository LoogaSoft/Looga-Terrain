// Looga Stamps placement passes for MicroVerse parity mode. Pass 0 adds one clear stamp to the clear map of a tile.
// Pass 1 writes the object candidates of one object stamp into three half-float targets. The candidate layout, the
// random values and the output precision reproduce MicroVerse 1.7 object stamps (MEASUREMENTS.md 10.4). Pass 2 writes
// the detail weights of one detail stamp. Pass 3 adds one path clear to an occlusion mask. Pass 4 keeps the larger of
// two detail layers. Pass 5 lowers a detail layer where a displacing stamp paints. The statement order follows the
// MicroVerse arithmetic, so the float results are the same.
Shader "Hidden/Looga/PlacementRaster"
{
    SubShader
    {
        ZTest Always
        ZWrite Off
        Cull Off

        CGINCLUDE
        #define LOOGA_STAMP_RASTER
        #include "UnityCG.cginc"
        #include "../Shaders/StampFalloff.hlsl"
        #include "../Shaders/TextureStampCore.hlsl"
        #include "../Shaders/PlacementFilters.hlsl"

        // Tile UV to stamp UV.
        float4x4 _TileToStamp;
        // Noise UV = tile UV * z + xy. z = tile size / 1000 m, xy = tile position / tile size.
        float3 _NoiseUv;
        // Clear map: x = index of the last covering clear / 256, y = sum of the clear weights.
        sampler2D _MainTex;
        float4 _MainTex_TexelSize;
        float _ClearLayer;
        sampler2D _ClearMask;
        // Occlusion masks of path clears. Placement mask: z trees, w details. Object mask: x objects. Black: no
        // occlusion.
        sampler2D _PlacementMask;
        sampler2D _ObjectMask;
        ENDCG

        // Pass 0: clear stamp. The source is the previous clear map.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0

            struct VertexInput
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct FragmentInput
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 stampUv : TEXCOORD1;
            };

            FragmentInput vert(VertexInput input)
            {
                FragmentInput output;
                output.vertex = UnityObjectToClipPos(input.vertex);
                output.uv = input.uv;
                output.stampUv = mul(_TileToStamp, float4(input.uv, 0, 1)).xy;
                return output;
            }

            float2 frag(FragmentInput input) : SV_Target
            {
                float2 noiseUv = (input.uv * _NoiseUv.z) + _NoiseUv.xy;
                float weight = saturate(FilterWeight(input.uv, input.stampUv, noiseUv)) * TextureMask(input.uv);
                float2 previous = tex2D(_MainTex, input.uv).xy;
                if (weight > 0)
                {
                    previous.x = _ClearLayer / 256;
                    previous.y = previous.y + weight;
                }
                return previous;
            }
            ENDCG
        }

        // Pass 1: object candidates. Each target texel is one candidate cell. MicroVerse layout: the source is the
        // Poisson disk. Blue Noise layout (LOOGA_BLUE_NOISE_LAYOUT): one candidate for each world cell of a window.
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0
            #pragma multi_compile_local __ LOOGA_BLUE_NOISE_LAYOUT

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
            float _InstanceCount;
            float _YCount;
            // x: first row of the target, y: rows of the target, as shares of all rows. (0, 1) is all rows.
            float2 _CandidateRows;
            float _Seed;
            float _DiskStrength;
            // 64 x 64 random values, point sampled with repeat.
            sampler2D _RandomTex;

            #if defined(LOOGA_BLUE_NOISE_LAYOUT)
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
            #endif

            struct VertexInput
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct FragmentInput
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                #if defined(LOOGA_BLUE_NOISE_LAYOUT)
                // UV of the target of this pass.
                float2 localUv : TEXCOORD1;
                #endif
            };

            struct CandidateOutput
            {
                float4 positionWeight : SV_Target0;
                float4 rotation : SV_Target1;
                float4 scaleIndex : SV_Target2;
            };

            FragmentInput vert(VertexInput input)
            {
                FragmentInput output;
                output.vertex = UnityObjectToClipPos(input.vertex);
                output.uv = float2(input.uv.x, input.uv.y * _CandidateRows.y + _CandidateRows.x);
                #if defined(LOOGA_BLUE_NOISE_LAYOUT)
                output.localUv = input.uv;
                #endif
                return output;
            }

            #if defined(LOOGA_BLUE_NOISE_LAYOUT)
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
            #endif

            float4 NextRandom(float cellIndex)
            {
                float2 uv = cellIndex;
                uv /= 64;
                uv.y /= 64;
                return tex2Dlod(_RandomTex, float4(uv, 0, 0));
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
                // The vertices of the terrain are at the texel centres.
                float2 texels = _Heightmap_TexelSize.zw;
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
                    float ground = _Heightmap.SampleLevel(looga_linear_clamp_sampler, (at * (texels - 1) + 0.5) / texels, 0) *
                        _RealHeight;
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
                #if defined(LOOGA_BLUE_NOISE_LAYOUT)
                // One candidate in each world cell of the window, in row order. Only the tile whose half-open
                // rectangle holds the candidate keeps it.
                uint column = (uint)(input.localUv.x * 512);
                uint candidate = ((uint)_FirstRow + (uint)(input.localUv.y * _PassRows)) * 512 + column;
                int2 cell = int2(_CellX + (int)(candidate % (uint)_CellsAcross),
                    _CellZ + (int)(candidate / (uint)_CellsAcross));
                float2 fraction = 0.5 + (CellRandom(cell, 0).xy - 0.5) * _Looseness;
                float2 world = (float2(cell) + fraction) * _CellSize;
                float2 uv = (world - _TileRect.xy) / (_TileRect.zw - _TileRect.xy);
                bool outside = candidate >= (uint)_CellCount || any(world < _TileRect.xy) || any(world >= _TileRect.zw);
                #else
                // Candidate cell on a sqrt(count) grid, moved by the disk. The last row and column can leave the tile.
                float cellCount = sqrt(_InstanceCount);
                float cellIndex = floor(floor(input.uv.y * _YCount) * 512 + input.uv.x * 512);
                float x = floor(cellIndex % cellCount);
                float y = floor(cellIndex / cellCount);
                float2 uv = float2(x, y);

                float diskU = input.uv.x;
                diskU += input.uv.y;
                diskU *= _InstanceCount * 3.1927;
                diskU += _Seed;
                diskU %= _MainTex_TexelSize.z;
                diskU *= _MainTex_TexelSize.x;
                float2 disk = tex2D(_MainTex, float2(diskU, 0.5)).xy * _DiskStrength;
                uv += disk;
                uv /= floor(cellCount);
                #endif

                float2 stampUv = mul(_TileToStamp, float4(uv, 0, 1)).xy;
                float2 noiseUv = (uv * _NoiseUv.z) + _NoiseUv.xy;
                float mask = 1.0 - tex2D(_PlacementMask, uv).b;
                float mask2 = 1.0 - tex2D(_ObjectMask, uv).r;
                float result = FilterWeight(uv, stampUv, noiseUv);
                float height0;
                float2 gradient = HeightGradient(uv, height0);
                float height = _Heightmap.Sample(looga_linear_clamp_sampler, uv);
                float textureMask = TextureMask(uv);

                #if defined(LOOGA_BLUE_NOISE_LAYOUT)
                float r = CellRank(cell);
                float w = result * textureMask * mask * mask2;
                if (outside || w < r)
                {
                    w = -1;
                }
                #else
                float r = NextRandom(cellIndex * 3).x;
                float w = result * textureMask * mask * mask2;
                if (uv.x < 0 || uv.x > 1 || uv.y < 0 || uv.y > 1 || w < r || cellIndex > _InstanceCount)
                {
                    w = -1;
                }
                #endif
                // The clear factor applies after the spawn test. The sum removes the candidate only when it reaches 1.
                float2 clearMask = tex2D(_ClearMask, uv).xy;
                if (round(clearMask.r * 256) > _ClearLayer + 0.5)
                {
                    w *= 1.0 - clearMask.y;
                }
                float3 normal = normalize(float4(gradient.x, 1.0, gradient.y, height0)).xyz;
                if (_FloatsOnWater)
                {
                    // Floating objects: upright on the water level, and only over water.
                    float2 water = _WaterField.SampleLevel(looga_linear_clamp_sampler, uv * _WaterFieldScale, 0).xy;
                    float waterHeight = (water.y - _WaterTerrainHeight) / _WaterRealHeight;
                    if (water.x >= 0 || height >= waterHeight)
                    {
                        w = -1;
                    }
                    height = waterHeight;
                    normal = float3(0, 1, 0);
                }

                CandidateOutput output = (CandidateOutput)0;
                if (w > 0)
                {
                    #if defined(LOOGA_BLUE_NOISE_LAYOUT)
                    float4 randomValues = CellRandom(cell, 1);
                    #else
                    float4 randomValues = NextRandom(cellIndex * 5);
                    #endif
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

                        #if defined(LOOGA_BLUE_NOISE_LAYOUT)
                        randomValues = CellRandom(cell, 2);
                        #else
                        randomValues = NextRandom(cellIndex * 3 + 1927);
                        #endif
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
                            float ground = _Heightmap.Sample(looga_linear_clamp_sampler, uv);
                            float lowest = ground;
                            [unroll]
                            for (int k = 0; k < 8; ++k)
                            {
                                float2 direction;
                                sincos(k * 0.7853982, direction.y, direction.x);
                                lowest = min(lowest, _Heightmap.Sample(looga_linear_clamp_sampler,
                                    uv + direction * radius));
                                lowest = min(lowest, _Heightmap.Sample(looga_linear_clamp_sampler,
                                    uv + direction * radius * 0.5));
                            }
                            height -= (ground - lowest) * prototype.groundFit;
                        }

                        float3 slopeAlign = lerp(float3(0, 0, 0), float3(normal.z * 90, 0, normal.x * -90),
                            prototype.slopeAlignment);
                        slopeAlign = radians(slopeAlign);
                        float4 slopeRotation = EulerToQuaternion(slopeAlign);
                        if (!_FloatsOnWater && prototype.flags & LOOGA_PROTOTYPE_LAY)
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
                        #if defined(LOOGA_BLUE_NOISE_LAYOUT)
                        // The position in the cell. The CPU adds the cell.
                        output.positionWeight.xz = fraction;
                        #else
                        output.positionWeight.xz = uv;
                        #endif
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

            struct VertexInput
            {
                float4 vertex : POSITION;
                float2 uv : TEXCOORD0;
            };

            struct FragmentInput
            {
                float4 vertex : SV_POSITION;
                float2 uv : TEXCOORD0;
                float2 stampUv : TEXCOORD1;
            };

            FragmentInput vert(VertexInput input)
            {
                FragmentInput output;
                output.vertex = UnityObjectToClipPos(input.vertex);
                output.uv = input.uv;
                output.stampUv = mul(_TileToStamp, float4(input.uv, 0, 1)).xy;
                return output;
            }

            // The half return type and the R8 target convert like the MicroVerse detail pass.
            half frag(FragmentInput input) : SV_Target
            {
                float2 noiseUv = (input.uv * _NoiseUv.z) + _NoiseUv.xy;
                float mask = 1.0 - tex2D(_PlacementMask, input.uv).w;
                float result = saturate(FilterWeight(input.uv, input.stampUv, noiseUv));
                float textureMask = TextureMask(input.uv);
                float w = result * mask * textureMask;
                if (w < _WeightRange.x || w > _WeightRange.y)
                {
                    w = 0;
                }
                // Unlike the object pass, the clear sum always lowers the detail weight.
                float2 clearMask = tex2D(_ClearMask, input.uv).xy;
                if (round(clearMask.r * 256) > _ClearLayer)
                {
                    w *= 1.0 - clearMask.g;
                }
                return saturate(w);
            }
            ENDCG
        }

        // Pass 3: path clear. The source is the previous occlusion mask. Each channel keeps the larger of its previous
        // value and 1 - smoothstep(width, width + smoothness, distance outside the path width).
        Pass
        {
            CGPROGRAM
            #pragma vertex vert
            #pragma fragment frag
            #pragma target 5.0

            // Path distance field: x = distance outside the path width, in metres.
            sampler2D _PathDistance;
            // Width and smoothness for each mask channel, in metres. A negative width keeps the channel.
            float4 _MaskWidth;
            float4 _MaskSmoothness;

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

            float4 frag(FragmentInput input) : SV_Target
            {
                float4 previous = tex2D(_MainTex, input.uv);
                float distance = tex2D(_PathDistance, input.uv).x;
                float4 clear = 1.0 - smoothstep(_MaskWidth, _MaskWidth + _MaskSmoothness, distance);
                clear = max(previous, clear);
                return float4(_MaskWidth.x >= 0 ? clear.x : previous.x, _MaskWidth.y >= 0 ? clear.y : previous.y,
                    _MaskWidth.z >= 0 ? clear.z : previous.z, _MaskWidth.w >= 0 ? clear.w : previous.w);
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

            sampler2D _Merge;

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

            half frag(FragmentInput input) : SV_Target
            {
                return max(tex2D(_MainTex, input.uv).r, tex2D(_Merge, input.uv).r);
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

            sampler2D _Merge;
            float _Displacement;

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

            half frag(FragmentInput input) : SV_Target
            {
                return tex2D(_MainTex, input.uv).r * (1 - _Displacement * tex2D(_Merge, input.uv).r);
            }
            ENDCG
        }
    }
}
