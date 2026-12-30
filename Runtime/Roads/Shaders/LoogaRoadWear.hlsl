#ifndef LOOGA_ROAD_WEAR_INCLUDED
#define LOOGA_ROAD_WEAR_INCLUDED

// Wear of the Looga road shader, placed in road coordinates. LoogaRoadSlabs writes them into the second UV set of each
// slab: x = distance across from the center line (right positive), y = distance along the spline, z = half width and
// w = a random value of the spline, all in meters except w. On a pad or a junction patch z is zero and x is the
// distance inward from the rim. The vertex color (red) marks a road side that runs along a pad: it gets no edge wear.
//
// A road gets two wheel tracks and an oil stripe in each lane. Roads and pads get an edge band or a broken edge
// (LoogaRoadEdge.hlsl), and cracks.
//
// The cracks are three networks on top of each other: large blocks, webs of half that size, and fatigue (alligator)
// webs. World-space noise at several sizes gives each point a damage value, and each network shows above its own
// damage. So the cracks lie in patches of any form, fine webs lie inside coarser ones, and nothing follows the road or
// a fixed direction. A part of the cracks of each network is left out at random, so the cells stay open.
//
// Fatigue cracking breaks the asphalt into blocks of 15 to 40 cm. The cracks between them are wide and dark, their
// edges ravel to a lighter, rough rim, each block tilts a little and some blocks sink. The crack grooves and the block
// tilts bend the normal through slopes that come from the crack shapes, not from screen derivatives of a height, so
// they stay still while the camera moves. Every line is antialiased with the size of a pixel on the ground, and a
// crack keeps at least one pixel of width far away (RoadCrack).

// The rim of a road slab lies this far inside the road edge (LoogaRoadSlabs.LipInset). A pad rim is at depth zero.
static const float RoadRimInset = 0.25;

struct RoadWear
{
    // Coverage of open cracks, of their ravelled rims, of tar seals and of repairs, from 0 to 1.
    half crack;
    half rim;
    half seal;
    half repair;
    // Age of the repair at this pixel relative to the road, from 0 (new) to 1.
    half repairAge;
    // Darkening of sunken blocks, from 0 to 1.
    half sunken;
    // Slope of the crack grooves and block tilts in world X and Z (height change per meter).
    float2 slope;
};

float RoadHash(float2 p)
{
    float3 p3 = frac(p.xyx * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

// Smooth value noise along a line. The key selects an independent noise.
float RoadNoise(float x, float key)
{
    float cell = floor(x);
    float f = x - cell;
    f = f * f * (3.0 - 2.0 * f);
    return lerp(RoadHash(float2(cell, key)), RoadHash(float2(cell + 1.0, key)), f);
}

// Antialiased coverage of a band of the given width at a distance from its center line.
half RoadBand(float distance, float width, float pixel)
{
    return half(saturate((0.5 * width - distance) / pixel + 0.5) * saturate(width / pixel));
}

// The size of a pixel on the ground: the larger change of world X or Z across one pixel. Footprint holds the change
// of world XZ across one pixel to the right (xy) and one pixel up (zw).
float RoadPixel(float4 footprint)
{
    return max(max(abs(footprint.x) + abs(footprint.z), abs(footprint.y) + abs(footprint.w)), 1e-4);
}

// The change of a value for each meter of world X and Z, from its change across one pixel to the right (dx) and one
// pixel down (dy).
float2 RoadGradient(float dx, float dy, float4 footprint)
{
    float det = footprint.x * footprint.w - footprint.y * footprint.z;
    det = abs(det) > 1e-10 ? det : 1e-10;
    return float2(dx * footprint.w - dy * footprint.y, dy * footprint.x - dx * footprint.z) / det;
}

// The size of a pixel across a crack: the footprint along the crack normal. Screen derivatives of the offset are not
// used: they jump at the kinks of the warped cells and widen thin cracks in whole 2 x 2 pixel blocks.
float RoadCrackPixel(float4 footprint, float2 normal)
{
    return max(abs(dot(footprint.xy, normal)) + abs(dot(footprint.zw, normal)), 1e-4);
}

// The height of a V groove at a signed offset from its center: the depth at the center, zero at the width.
float RoadGrooveHeight(float offset, float width)
{
    return -_CrackDepth * saturate(1.0 - abs(offset) / max(width, 1e-5));
}

// Antialiased coverage of a crack at a signed offset from its center line. Adds the slope of its V groove: the
// height rises from the bottom at the center to the road surface at the full width, in the direction of increasing
// offset (normal, world XZ). The slope is the mean over one pixel (the height change across the pixel divided by its
// size), so the groove has no sharp normal steps that flicker.
// The antialiasing uses the size of a pixel across the crack, so a crack that runs away from the camera stays sharp.
// A crack narrower than a pixel is drawn one pixel wide, and its contrast falls by (width / pixel) ^ exponent; with
// _CrackDistance 0 the exponent is 1 (the true mean), with 1 it is 0.3. Spacing is the distance between parallel
// cracks: the widened crack stays below a fifth of it, so a dense crack network does not become a dark area.
// Pixel is the size of a pixel across the crack (RoadCrackPixel).
half RoadCrackAt(float offset, float width, float pixel, float2 normal, float spacing, inout float2 slope)
{
    float distance = abs(offset);
    float groove = (RoadGrooveHeight(offset + 0.5 * pixel, width) - RoadGrooveHeight(offset - 0.5 * pixel, width)) /
        pixel;
    slope += normal * groove;
    float visible = min(max(width, pixel), max(width, spacing * 0.2));
    float strength = width > 0.0 ? pow(saturate(width / visible), lerp(1.0, 0.3, _CrackDistance)) : 0.0;
    return half(saturate((0.5 * visible - distance) / pixel + 0.5) * saturate(visible / pixel) * strength);
}

// A crack whose offset is a distance in meters along the normal (world XZ).
half RoadCrack(float offset, float width, float4 footprint, float2 normal, float spacing, inout float2 slope)
{
    return RoadCrackAt(offset, width, RoadCrackPixel(footprint, normal), normal, spacing, slope);
}

// The Voronoi cell at a position. All lengths are in cell units.
struct RoadCell
{
    // The distance to the nearest edge of the cell, and the direction from the cell across that edge.
    float distance;
    float2 normal;
    // The way from the position to the point of the cell.
    float2 toPoint;
    float2 id;
    // The cell on the other side of the nearest edge.
    float2 neighbor;
};

RoadCell RoadFindCell(float2 position)
{
    RoadCell result;
    float2 cell = floor(position);
    float2 local = position - cell;
    float nearest = 8.0;
    // The way to the point of each of the nine cells. The second loop uses the same points.
    float2 points[9];
    result.toPoint = 0.0;
    result.id = cell;
    [unroll]
    for (int y = -1; y <= 1; y++)
    {
        [unroll]
        for (int x = -1; x <= 1; x++)
        {
            float2 toPoint = float2(x, y) + RoadCellOffset(cell + float2(x, y)) - local;
            points[y * 3 + x + 4] = toPoint;
            float d = dot(toPoint, toPoint);
            result.toPoint = d < nearest ? toPoint : result.toPoint;
            result.id = d < nearest ? cell + float2(x, y) : result.id;
            nearest = min(nearest, d);
        }
    }
    result.distance = 8.0;
    result.normal = float2(1.0, 0.0);
    result.neighbor = result.id;
    [unroll]
    for (int j = -1; j <= 1; j++)
    {
        [unroll]
        for (int i = -1; i <= 1; i++)
        {
            float2 toPoint = points[j * 3 + i + 4];
            float2 between = toPoint - result.toPoint;
            float length2 = dot(between, between);
            float2 direction = between * rsqrt(max(length2, 1e-8));
            float edge = length2 > 1e-6 ? dot(0.5 * (result.toPoint + toPoint), direction) : 8.0;
            result.normal = edge < result.distance ? direction : result.normal;
            result.neighbor = edge < result.distance ? cell + float2(i, j) : result.neighbor;
            result.distance = min(result.distance, edge);
        }
    }
    return result;
}

// The width of the crack between two cells, relative to the width of the network. Kept is the part of the cracks that
// exists. Both cells give the same value, so the two sides of a crack match.
float RoadCrackShare(RoadCell cell, float kept)
{
    float random = RoadHash(cell.id + cell.neighbor + 0.5);
    return random < kept ? lerp(1.25, 0.45, random / kept) : 0.0;
}

// The coverage of a crack network with cells of the given size. Where the cells are smaller than a few pixels, the
// lines cannot show, so the coverage moves to the mean of the network: the crack length per area of Voronoi cells
// (2 / size) times the width, made wider by _CrackDistance. The cracked area then keeps its tone far away.
half RoadNetworkCoverage(half lines, float width, float size, float pixel)
{
    float detail = saturate(size / (pixel * 4.0) - 0.5);
    float mean = saturate(2.0 * width / size * lerp(1.0, 1.8, _CrackDistance));
    return half(lerp(mean, lines, detail));
}

// The noise map at a size in meters. Pixel is the size of a pixel on the ground.
half4 RoadNoiseAt(float2 positionXZ, float size, float pixel)
{
    // The noise map has 512 texels on a side.
    return SAMPLE_TEXTURE2D_LOD(_NoiseMap, sampler_NoiseMap, positionXZ / size, log2(max(pixel * 512.0 / size, 1.0)));
}

// The warp that bends (3 m noise) and roughens (0.6 m noise) the cell edges, in cell units.
float2 RoadWarp(float2 positionXZ, float pixel)
{
    // The mip level of the small noise is at least 2, so its texels do not show as steps on the crack edges.
    return (RoadNoiseAt(positionXZ, 3.0, pixel).rg - 0.5) * 1.2 +
        (RoadNoiseAt(positionXZ, 0.6, max(pixel, 0.0047)).rg - 0.5) * 0.32;
}

// The change of the warp for each meter: xy for its x value and zw for its y value. It comes from points some
// centimeters apart. The change from pixel to pixel is only a few color steps of the noise map, so it is noise.
float4 RoadWarpGradient(float2 positionXZ, float2 warp, float pixel)
{
    float reach = max(0.025, pixel);
    float2 changeX = (RoadWarp(positionXZ + float2(reach, 0.0), pixel) - warp) / reach;
    float2 changeZ = (RoadWarp(positionXZ + float2(0.0, reach), pixel) - warp) / reach;
    return float4(changeX.x, changeZ.x, changeX.y, changeZ.y);
}

// The distance in meters on the road from a point to the edge of its warped cell, and the direction of that edge in
// world XZ. The warp stretches and compresses the cells. In a stretched part the cell distance changes slowly, so a
// crack would become a wide blob there without this correction.
float RoadEdgeDistance(RoadCell cell, float size, float4 warpGradient, out float2 normal)
{
    float2 change = cell.normal + size * (cell.normal.x * warpGradient.xy + cell.normal.y * warpGradient.zw);
    float rate = length(change);
    normal = rate > 1e-3 ? change / rate : cell.normal;
    return cell.distance * size / clamp(rate, 0.3, 4.0);
}

// A crack network between warped Voronoi cells of the given size (meters). Returns the crack coverage and adds the
// groove slopes.
half RoadCellCracks(float2 positionXZ, float size, float2 warp, float4 warpGradient, float width, float kept,
    float4 footprint, inout float2 slope)
{
    half cracks = 0.0h;
    [branch]
    if (width > 1e-4)
    {
        RoadCell cell = RoadFindCell(positionXZ / size + warp);
        float2 normal;
        float distance = RoadEdgeDistance(cell, size, warpGradient, normal);
        half lines = RoadCrack(distance, width * RoadCrackShare(cell, kept), footprint, -normal, size, slope);
        cracks = RoadNetworkCoverage(lines, width * kept, size, RoadPixel(footprint));
    }
    return cracks;
}

// Rectangular repairs aligned with the road: one lane or the full width, 3 to 12 m long. Returns the coverage, the
// distance to the nearest repair edge and the age of the repair (0 to 1 of the road age).
half RoadRepairs(float across, float along, float halfWidth, float twoLanes, float key, float pixel,
    out float seamDistance, out half repairAge)
{
    half cover = 0.0h;
    seamDistance = 1e3;
    repairAge = 0.0h;
    [unroll]
    for (int k = -1; k <= 0; k++)
    {
        float cell = floor(along / _RepairSpacing) + k;
        float present = step(RoadHash(float2(cell, key + 11.0)), _RepairChance);
        float start = (cell + RoadHash(float2(cell, key + 12.0)) * 0.6) * _RepairSpacing;
        float length = lerp(3.0, 12.0, RoadHash(float2(cell, key + 13.0)));
        // A repair on a two-lane road covers one lane, or now and then the full width.
        float lane = twoLanes * step(0.3, RoadHash(float2(cell, key + 14.0)));
        float side = RoadHash(float2(cell, key + 15.0)) < 0.5 ? -1.0 : 1.0;
        float low = lane > 0.5 ? (side > 0.0 ? -0.25 : -halfWidth - 1.0) : -halfWidth - 1.0;
        float high = lane > 0.5 ? (side > 0.0 ? halfWidth + 1.0 : 0.25) : halfWidth + 1.0;
        float inside = min(min(along - start, start + length - along), min(across - low, high - across));
        half covered = half(saturate(inside / pixel + 0.5) * present);
        repairAge = covered > cover ? half(lerp(0.2, 0.75, RoadHash(float2(cell, key + 16.0)))) : repairAge;
        cover = max(cover, covered);
        seamDistance = min(seamDistance, lerp(1e3, abs(inside), present));
    }
    return cover;
}

// The wear of one pixel. The noise is the large wear noise. The fine noise is the same texture at a small size, for
// ragged borders. Footprint is the change of world XZ across one pixel (RoadPixel). Edge damage adds to the damage.
// Joined marks a road side along a pad. Edge normal returns the direction from the slab edge inward (world XZ), or
// zero on the rounded lip, and edge the distance to the slab edge.
RoadWear RoadEvaluateWear(float4 road, half joined, float2 positionXZ, float4 footprint, half4 noise, half4 fine,
    half edgeDamage, out half tracks, out half oil, out half dust, out float edge, out float2 edgeNormal)
{
    RoadWear wear;
    wear.slope = 0.0;
    float isRoad = step(0.01, road.z);
    float halfWidth = max(road.z, 0.01);
    float across = road.x;
    float along = road.y;
    // The key of the noises of this road: a whole number, so the hashes do not change with the interpolation error
    // of the vertex value. A fraction made the crack widths jump from pixel to pixel, which flickered while the view
    // moved.
    float key = round(road.w * 977.0);
    float twoLanes = isRoad * step(3.0, halfWidth);

    float pixel = RoadPixel(footprint);
    // The road direction in world XZ. It comes from smooth values, so it does not flicker.
    float2 gradient = RoadGradient(ROAD_DDX(road.x, RoadVgSteps.roadDx.x), ROAD_DDY(road.x, RoadVgSteps.roadDy.x),
        footprint);
    // On a road the gradient of x points right, on a pad it points inward from the rim.
    float2 inward = gradient * rsqrt(max(dot(gradient, gradient), 1e-8));
    float2 right = inward;

    // Distance inward from the slab edge. A road side along a pad and a pad rim where a road joins have no edge.
    edge = lerp(road.x, halfWidth - abs(across) + joined * 10.0, isRoad);
    edgeNormal = isRoad > 0.5 ? right * (across < 0.0 ? 1.0 : -1.0) : inward;
    // On the rounded lip the road coordinates keep their rim values, so they give no direction. Zero tells the
    // caller to use the mesh normal.
    edgeNormal = dot(gradient, gradient) > 0.04 ? edgeNormal : 0.0;

    // Wheel tracks and the oil stripe of the lane at this point. Traffic wanders a little along the road.
    float laneCenter = twoLanes * (across < 0.0 ? -0.5 : 0.5) * halfWidth;
    float inLane = across - laneCenter - (RoadNoise(along / 23.0, key + 21.0) - 0.5) * 0.4;
    float track = abs(inLane) - _TrackOffset;
    tracks = half(isRoad * exp(-track * track / (2.0 * _TrackWidth * _TrackWidth)));
    oil = half(isRoad * exp(-inLane * inLane / (2.0 * _OilWidth * _OilWidth)) *
        lerp(0.6, 1.0, RoadNoise(along / 9.0, key + 22.0)));

    dust = 0.0h;
    half edgeGap = 0.0h;
#if !defined(_BROKEN_EDGE)
    // The edge band: ground on the slab edge. Its width changes along the edge with world-space noise at about 8 and
    // 30 m, from a crumbling edge to gravel washed far onto the asphalt. Near the inner border the asphalt breaks
    // into chunks. Each chunk turns to ground at its own distance, so the border follows the chunk outlines, and a
    // narrow gap separates the loose chunks. The surface adds full ground on the outer part of the lip.
    float fromRim = edge - isRoad * RoadRimInset;
    half wander = ROAD_SAMPLE_XZ(_NoiseMap, sampler_NoiseMap, positionXZ, 8.0).b * 0.4h +
        ROAD_SAMPLE_ZX(_NoiseMap, sampler_NoiseMap, positionXZ.yx, 30.0).b * 0.6h;
    float border = lerp(_EdgeWidthMin, _EdgeWidth, smoothstep(0.3, 0.7, wander)) + (fine.b - 0.5) * 0.25;
    [branch]
    if (fromRim < border + _EdgeChunkSize * 2.0)
    {
        // The fine noise bends the chunk outlines, so they are not straight.
        float2 chunkWarp = RoadWarp(positionXZ, pixel) * 0.75;
        float4 chunkWarpGradient = RoadWarpGradient(positionXZ, chunkWarp / 0.75, pixel) * 0.75;
        RoadCell chunk = RoadFindCell(positionXZ / _EdgeChunkSize + chunkWarp);
        // The chunks fade to a plain border where they are smaller than a few pixels, so they do not shimmer far
        // away.
        float chunkDetail = saturate(_EdgeChunkSize / (pixel * 6.0) - 0.5);
        float jitter = (RoadHash(chunk.id + 17.3) - 0.5) * 2.0 * _EdgeChunkSize * chunkDetail;
        float inside = border + jitter - fromRim;
        dust = half(smoothstep(-0.06, 0.06, inside));
        float nearBorder = 1.0 - smoothstep(0.0, _EdgeChunkSize * 1.5, abs(border - fromRim));
        float2 chunkNormal;
        float chunkDistance = RoadEdgeDistance(chunk, _EdgeChunkSize, chunkWarpGradient, chunkNormal);
        edgeGap = RoadCrack(chunkDistance, _CrackWidth * 0.6 * nearBorder * chunkDetail, footprint, -chunkNormal,
            _EdgeChunkSize, wear.slope) * (1.0h - dust);
    }
#endif

    half open = 0.0h;
    half seal = 0.0h;

    // The damage: world-space noise with patches of about 12, 5 and 2 m. The samples turn against each other, so
    // their repetition does not line up. The fine noise makes the patch borders ragged.
    float2x2 turnB = float2x2(0.8, -0.6, 0.6, 0.8);
    float2x2 turnC = float2x2(0.28, 0.96, -0.96, 0.28);
    half4 noiseB = ROAD_SAMPLE(_NoiseMap, sampler_NoiseMap, mul(turnB, positionXZ) / 21.0,
        mul(turnB, RoadVgSteps.positionDx.xz) / 21.0, mul(turnB, RoadVgSteps.positionDy.xz) / 21.0);
    half4 noiseC = ROAD_SAMPLE(_NoiseMap, sampler_NoiseMap, mul(turnC, positionXZ) / 7.3,
        mul(turnC, RoadVgSteps.positionDx.xz) / 7.3, mul(turnC, RoadVgSteps.positionDy.xz) / 7.3);
    float ragged = (fine.r - 0.5) * 0.18;
    float damage = noise.r * 0.4 + noiseB.r * 0.35 + noiseC.g * 0.25 + ragged + edgeDamage;
    float damageB = noise.g * 0.35 + noiseB.g * 0.35 + noiseC.r * 0.3 - ragged + edgeDamage;
    // The crack width changes along each crack.
    float widthNoise = _CrackWidth * lerp(0.45, 1.4, smoothstep(0.2, 0.7, noiseC.b + fine.g - 0.3));

    // Large blocks on old stretches, webs of half their size where the damage is higher, and fatigue webs where it is
    // highest. The fatigue cracks are widest in the middle of a patch.
    float blockWidth = widthNoise * smoothstep(_BlockStart, _BlockStart + 0.08, damageB);
    float webWidth = widthNoise * 0.8 * smoothstep(_BlockStart + 0.03, _BlockStart + 0.1, 0.5 * (damage + damageB));
    float zone = smoothstep(_AlligatorStart, _AlligatorStart + 0.05, damage);
    float heart = smoothstep(_AlligatorStart, _AlligatorStart + 0.18, damage);
    float fatigueWidth = widthNoise * lerp(0.8, 1.5, heart) * zone;
    half fatigueCrack = 0.0h;
    half rim = 0.0h;
    wear.sunken = 0.0h;
    [branch]
    if (max(max(blockWidth, webWidth), fatigueWidth) > 1e-4)
    {
        // The warp bends the cells of all networks. Larger cells get less of it.
        float2 warp = RoadWarp(positionXZ, pixel);
        float4 warpGradient = RoadWarpGradient(positionXZ, warp, pixel);
        open = max(open, RoadCellCracks(positionXZ, _BlockSize, warp * 0.35, warpGradient * 0.35, blockWidth, 0.7,
            footprint, wear.slope));
        open = max(open, RoadCellCracks(positionXZ + 37.0, _BlockSize * 0.45, warp * 0.7, warpGradient * 0.7,
            webWidth, 0.75, footprint, wear.slope));
        [branch]
        if (fatigueWidth > 1e-4)
        {
            // In the heart of a patch nearly all cracks exist. Toward the border the web opens up.
            float kept = lerp(0.6, 0.95, heart);
            RoadCell cell = RoadFindCell(positionXZ / _AlligatorSize + warp);
            float width = fatigueWidth * RoadCrackShare(cell, kept);
            float2 normal;
            float distance = RoadEdgeDistance(cell, _AlligatorSize, warpGradient, normal);
            fatigueCrack = RoadCrack(distance, width, footprint, -normal, _AlligatorSize, wear.slope);
            fatigueCrack = RoadNetworkCoverage(fatigueCrack, fatigueWidth * kept, _AlligatorSize, pixel);
            // The ravelled rim beside the crack: lighter loose aggregate. It fades out before it is two pixels wide,
            // so far away it does not cancel the dark cracks.
            float rimPixel = RoadCrackPixel(footprint, normal);
            rim = RoadBand(distance, width * 3.0, rimPixel) * (1.0h - fatigueCrack) *
                half(zone) * half(saturate(width * 3.0 / rimPixel - 1.0));
            // Each block tilts a little, and some blocks sink.
            float2 tilt = float2(RoadHash(cell.id + 0.37), RoadHash(cell.id + 5.71)) - 0.5;
            wear.slope += tilt * 2.0 * _AlligatorTilt * heart;
            wear.sunken = half(step(RoadHash(cell.id + 9.13), 0.18) * heart);
        }
    }
    open = max(open, max(fatigueCrack, edgeGap));

    // Repairs cover the cracks with new asphalt. A tar seam marks their edge.
    half repairAge = 0.0h;
    half repair = 0.0h;
    [branch]
    if (_RepairChance > 0.0h)
    {
        float seamDistance;
        repair = RoadRepairs(across, along, halfWidth, twoLanes, key, pixel, seamDistance, repairAge) * half(isRoad);
        seal = max(seal * (1.0h - repair), RoadBand(seamDistance, _SealWidth * isRoad, pixel));
        open *= 1.0h - repair * 0.9h;
        wear.slope *= 1.0 - repair * 0.9;
    }

    wear.crack = open;
    wear.rim = rim * (1.0h - repair);
    wear.seal = seal;
    wear.repair = repair;
    wear.repairAge = repairAge;
    wear.sunken *= 1.0h - repair;
    return wear;
}

#endif
