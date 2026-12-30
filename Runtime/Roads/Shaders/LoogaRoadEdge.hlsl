#ifndef LOOGA_ROAD_EDGE_INCLUDED
#define LOOGA_ROAD_EDGE_INCLUDED

// The broken edge of the Looga road shader. Toward its rim the asphalt breaks into chunks, the chunks lose their
// neighbors, and rubble lies on the ground outside them. The pixels between the pieces are cut away, so the terrain
// itself shows there. The slab stands above the ground, so the shader also follows the view ray down through each gap
// and draws the broken side of a piece where the ray meets it.

// The top of a slab stands this far above the ground, and its lip ends at this height (LoogaRoadSlabs.Thickness and
// LipLift).
static const float RoadThickness = 0.1;
static const float RoadLipLift = 0.01;
// The number of points along the view ray in a gap, down the side of a chunk and down the side of a stone.
static const int RoadChunkSteps = 6;
static const int RoadStoneSteps = 4;
// The height of the rubble as a part of its size.
static const float RoadStoneHeight = 0.4;
// This far inside the border the road is solid: no chunk there has a gap (RoadChunkAt).
static const float RoadSolidDepth = 1.2;
// The noise moves the border at most this far past its widest place (RoadEdgeBorder).
static const float RoadBorderBite = 0.45;

struct RoadEdge
{
    // The distance into the asphalt piece at this pixel, in meters. Negative values are gaps.
    float inside;
    // The direction from the piece outward at its nearest side, in world XZ.
    float2 normal;
    // A random value of the piece.
    float random;
    // How far the piece is broken off: 0 in the solid road, 1 for a loose piece.
    half loose;
    // 0 on the top of a piece. From above 0 to 1 on a broken side: the part of the height from the top to the ground.
    half side;
};

// The values of one pixel that all points along its view ray share.
struct RoadEdgePixel
{
    float2 positionXZ;
    // The place across the edge (RoadEdgePlace) and its change for each meter of world X and Z.
    float place;
    float2 gradient;
    // Where the solid road ends (RoadEdgeBorder).
    float border;
    float pixel;
};

// The place across the slab edge: positive is the distance inward from the rim, in meters, and from 0 to -1 it is the
// place on the lip. A side that joins another slab stays solid.
float RoadEdgePlace(float4 road, half2 joins)
{
    float isRoad = step(0.01, road.z);
    float inward = lerp(road.x, road.z - abs(road.x) - RoadRimInset + joins.x * 10.0, isRoad);
    return lerp(inward, 0.0, saturate(joins.y * 6.0)) - joins.y;
}

// Where the solid road ends, as a place across the edge (RoadEdgePlace). World-space noise at three sizes moves it
// from the outer part of the lip to _EdgeWidth inside the rim.
float RoadEdgeBorder(float2 positionXZ, float pixel)
{
    float wander = RoadNoiseAt(positionXZ, 9.0, pixel).g * 0.5 +
        RoadNoiseAt(float2(positionXZ.y, -positionXZ.x), 31.0, pixel).r * 0.5;
    float bite = RoadNoiseAt(positionXZ.yx, 3.7, pixel).r - 0.5;
    return lerp(-0.45, _EdgeWidth, smoothstep(0.38, 0.72, wander)) + bite * 0.9;
}

// The distance into the part of the road that has no gaps. Negative values can be a gap.
float RoadSolidPlace(float4 road, half2 joins, float2 positionXZ, float pixel)
{
    float place = RoadEdgePlace(road, joins) - RoadSolidDepth;
    [branch]
    if (place < _EdgeWidth + RoadBorderBite) place -= RoadEdgeBorder(positionXZ, pixel);
    return place;
}

// The chunk of asphalt at a point, moved by offset from the pixel. The whole chunk stays or goes, from the place of
// its center. The gaps grow outward.
RoadEdge RoadChunkAt(RoadEdgePixel at, float2 offset)
{
    float2 position = at.positionXZ + offset;
    float2 bend = RoadNoiseAt(position, 2.3, at.pixel).rg - 0.5;
    float2 rough = RoadNoiseAt(position, 0.45, at.pixel).gr - 0.5;
    RoadCell cell = RoadFindCell(position / _EdgeChunkSize + bend * 0.8 + rough * 0.22);
    float center = at.place + dot(at.gradient, offset) +
        clamp(dot(at.gradient, cell.toPoint) * _EdgeChunkSize, -0.4, 0.4);
    float broken = at.border - center + (RoadHash(cell.id + 17.3) - 0.5) * 0.7;
    float gap = 0.03 * saturate(broken / 0.9 + 0.65) * lerp(0.3, 1.7, RoadHash(cell.id + 3.9));
    RoadEdge piece;
    piece.inside = cell.distance * _EdgeChunkSize - gap;
    piece.normal = cell.normal;
    piece.random = RoadHash(cell.id + 8.1);
    piece.loose = half(saturate(broken / 0.6 + 0.5));
    piece.side = 0.0h;
    bool gone = broken > 0.0 && RoadHash(cell.id + 41.7) < saturate(broken / 0.6 + 0.3);
    piece.inside = gone ? -1.0 : piece.inside;
    // Pieces that are smaller than a few pixels become a plain border, so they do not flicker far away.
    float detail = saturate(_EdgeChunkSize / (at.pixel * 5.0) - 0.4);
    piece.inside = lerp(center - at.border + 0.1, piece.inside, detail);
    piece.loose *= half(detail);
    return piece;
}

// The rubble at a point, moved by offset from the pixel. It lies in the places of lost chunks and thins out toward the
// end of the lip.
RoadEdge RoadStoneAt(RoadEdgePixel at, float2 offset)
{
    float2 position = at.positionXZ + offset;
    float2 bend = RoadNoiseAt(position, 0.6, at.pixel).rg - 0.5;
    RoadCell cell = RoadFindCell(position / _RubbleSize + bend * 0.7);
    float center = at.place + dot(at.gradient, offset);
    float outside = at.border - center;
    float random = RoadHash(cell.id + 5.3);
    float kept = _RubbleAmount * smoothstep(-0.4, 0.0, outside) * (1.0 - smoothstep(0.2, 1.6, outside)) *
        (1.0 - smoothstep(0.75, 0.97, -center));
    float share = random / max(kept, 1e-3);
    RoadEdge piece;
    // The stones get smaller toward the outside, where few are kept.
    piece.inside = share < 1.0 ? (cell.distance - 0.05 - 0.22 * share) * _RubbleSize : -1.0;
    piece.normal = cell.normal;
    piece.random = RoadHash(cell.id + 8.1);
    piece.loose = 1.0h;
    piece.side = 0.0h;
    return piece;
}

// The broken edge at one pixel. PositionRWS is relative to the camera, and footprint is the change of the world XZ
// position across one pixel.
RoadEdge RoadEvaluateEdge(float4 road, half2 joins, float2 positionXZ, float3 positionRWS, float4 footprint)
{
    RoadEdge edge;
    edge.inside = 1.0;
    edge.normal = float2(1.0, 0.0);
    edge.random = 0.5;
    edge.loose = 0.0h;
    edge.side = 0.0h;
    RoadEdgePixel at;
    at.positionXZ = positionXZ;
    at.place = RoadEdgePlace(road, joins);
    at.gradient = RoadGradient(
        ROAD_DDX(at.place, RoadEdgePlace(road + RoadVgSteps.roadDx, joins + RoadVgSteps.joinsDx) - at.place),
        ROAD_DDY(at.place, RoadEdgePlace(road + RoadVgSteps.roadDy, joins + RoadVgSteps.joinsDy) - at.place),
        footprint);
    at.border = 0.0;
    at.pixel = RoadPixel(footprint);
    [branch]
    if (at.place < _EdgeWidth + RoadBorderBite + RoadSolidDepth)
    {
        at.border = RoadEdgeBorder(positionXZ, at.pixel);
        [branch]
        if (at.place < at.border + RoadSolidDepth)
        {
            edge = RoadChunkAt(at, 0.0);
            [branch]
            if (edge.inside < 0.0 && at.pixel < 0.02)
            {
                // The horizontal move of the view ray for each meter down.
                float2 move = positionRWS.xz / max(-positionRWS.y, 0.2 * length(positionRWS));
                float height = lerp(RoadThickness, RoadLipLift, smoothstep(0.0, 1.0, joins.y));
                // The depth below the slab top where the ray meets something.
                float reached = height;
                float last = 0.0;
                [loop]
                for (int index = 1; index <= RoadChunkSteps; index++)
                {
                    float next = height * index / float(RoadChunkSteps);
                    RoadEdge hit = RoadChunkAt(at, move * next);
                    if (hit.inside > 0.0)
                    {
                        // Halve the last step to find the side, so the steps do not show.
                        [unroll]
                        for (int refine = 0; refine < 3; refine++)
                        {
                            float middle = 0.5 * (last + next);
                            RoadEdge between = RoadChunkAt(at, move * middle);
                            bool within = between.inside > 0.0;
                            if (within) hit = between;
                            next = within ? middle : next;
                            last = within ? last : middle;
                        }
                        edge = hit;
                        edge.side = half(max(next / RoadThickness, 0.01));
                        reached = next;
                        break;
                    }
                    last = next;
                }
                // The rubble lies on the ground, lower than the slab top.
                last = max(height - _RubbleSize * RoadStoneHeight, 0.0);
                [branch]
                if (last < reached)
                {
                    RoadEdge stone = RoadStoneAt(at, move * last);
                    float start = last;
                    [loop]
                    for (int index = 1; index <= RoadStoneSteps && stone.inside <= 0.0; index++)
                    {
                        float next = lerp(start, height, index / float(RoadStoneSteps));
                        stone = RoadStoneAt(at, move * next);
                        if (stone.inside > 0.0)
                        {
                            [unroll]
                            for (int refine = 0; refine < 2; refine++)
                            {
                                float middle = 0.5 * (last + next);
                                RoadEdge between = RoadStoneAt(at, move * middle);
                                bool within = between.inside > 0.0;
                                if (within) stone = between;
                                next = within ? middle : next;
                                last = within ? last : middle;
                            }
                            stone.side = half(max((next - start) / RoadThickness, 0.01));
                        }
                        last = next;
                    }
                    if (stone.inside > 0.0 && last < reached) edge = stone;
                }
            }
        }
    }
    return edge;
}

#endif
