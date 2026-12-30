#ifndef LOOGA_ROAD_DERIVATIVES_INCLUDED
#define LOOGA_ROAD_DERIVATIVES_INCLUDED

// The change of the road values from pixel to pixel. A mesh pass takes it from the screen derivatives. The virtual
// geometry resolve (LoogaRoadVgResolve.hlsl) draws pixels of many triangles side by side, so there it comes from the
// triangle of each pixel. The step arguments below exist only in that pass.
#if defined(LOOGA_ROAD_VG_RESOLVE)
// The change for one pixel to the right (Dx) and one pixel down (Dy).
struct RoadSteps
{
    float3 positionDx;
    float3 positionDy;
    float4 roadDx;
    float4 roadDy;
    half2 joinsDx;
    half2 joinsDy;
};

// The fragment function sets it before RoadSurface.
static RoadSteps RoadVgSteps;

#define ROAD_DDX(value, step) (step)
#define ROAD_DDY(value, step) (step)
#define ROAD_SAMPLE(map, mapSampler, uv, uvDx, uvDy) SAMPLE_TEXTURE2D_GRAD(map, mapSampler, uv, uvDx, uvDy)
#else
#define ROAD_DDX(value, step) ddx(value)
#define ROAD_DDY(value, step) ddy(value)
#define ROAD_SAMPLE(map, mapSampler, uv, uvDx, uvDy) SAMPLE_TEXTURE2D(map, mapSampler, uv)
#endif

// A texture over world XZ that repeats after the given size in meters.
#define ROAD_SAMPLE_XZ(map, mapSampler, positionXZ, size) ROAD_SAMPLE(map, mapSampler, (positionXZ) / (size), \
    RoadVgSteps.positionDx.xz / (size), RoadVgSteps.positionDy.xz / (size))
// The same with X and Z swapped. The position argument is already swapped.
#define ROAD_SAMPLE_ZX(map, mapSampler, positionZX, size) ROAD_SAMPLE(map, mapSampler, (positionZX) / (size), \
    RoadVgSteps.positionDx.zx / (size), RoadVgSteps.positionDy.zx / (size))

#endif
