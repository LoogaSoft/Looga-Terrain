#ifndef LOOGA_STAMP_NOISE_INCLUDED
#define LOOGA_STAMP_NOISE_INCLUDED

// Values must agree with StampNoiseType in StampFalloff.cs.
#define LOOGA_NOISE_NONE 0
#define LOOGA_NOISE_FBM 1
#define LOOGA_NOISE_TEXTURE 2
#define LOOGA_NOISE_WORLEY 3
#define LOOGA_NOISE_WORM_FBM 4

// Random bits of a noise cell. The integer hash is exact at all cells, so the noise has no stripes far from the world
// origin and is the same on each graphics card.
uint NoiseHash(float2 cell)
{
    uint2 q = (uint2)(int2)cell;
    uint h = q.x * 0x8da6b343u ^ q.y * 0xd8163841u;
    h ^= h >> 16;
    h *= 0x7feb352du;
    h ^= h >> 15;
    h *= 0x846ca68bu;
    h ^= h >> 16;
    return h;
}

// Random direction of a noise cell, length 1.
float2 NoiseDirection(float2 cell)
{
    float angle = (NoiseHash(cell) & 0xffffu) * (6.2831853 / 65536.0);
    return float2(cos(angle), sin(angle));
}

float GradientNoise(float2 position)
{
    float2 cell = floor(position);
    float2 local = frac(position);
    float2 blend = local * local * (3.0 - 2.0 * local);
    float bottom = lerp(dot(NoiseDirection(cell), local),
        dot(NoiseDirection(cell + float2(1.0, 0.0)), local - float2(1.0, 0.0)), blend.x);
    float top = lerp(dot(NoiseDirection(cell + float2(0.0, 1.0)), local - float2(0.0, 1.0)),
        dot(NoiseDirection(cell + float2(1.0, 1.0)), local - float2(1.0, 1.0)), blend.x);
    return lerp(bottom, top, blend.y);
}

float FractalNoise(float2 position)
{
    float value = 0.5 * GradientNoise(position);
    position *= 2.01;
    value += 0.33 * GradientNoise(position);
    position *= 1.96;
    value += 0.17 * GradientNoise(position);
    return value;
}

// Feature point of a Worley cell, in cell units.
float2 WorleyPoint(float2 cell)
{
    uint h = NoiseHash(cell);
    return float2(h & 0xffffu, h >> 16) / 65536.0;
}

// Square root of the distance to the nearest feature point of the 3 x 3 cells around the position. At most 1.
float WorleyNoise(float2 position)
{
    float2 cell = floor(position);
    float2 local = frac(position);
    float nearest = 1;
    for (int x = -1; x <= 1; x++)
    {
        for (int y = -1; y <= 1; y++)
        {
            float2 offset = float2(x, y);
            nearest = min(nearest, length(WorleyPoint(cell + offset) + offset - local));
        }
    }
    return sqrt(nearest);
}

// Sine waves with one direction for each cell corner, blended across the cell.
float WormNoise(float2 position)
{
    const float frequency = 6.0;
    float2 cell = floor(position);
    float2 blend = frac(position);
    blend = blend * blend * (3.0 - 2.0 * blend);
    float bottom = lerp(sin(frequency * dot(position, NoiseDirection(cell))),
        sin(frequency * dot(position, NoiseDirection(cell + float2(1, 0)))), blend.x);
    float top = lerp(sin(frequency * dot(position, NoiseDirection(cell + float2(0, 1)))),
        sin(frequency * dot(position, NoiseDirection(cell + float2(1, 1)))), blend.x);
    return lerp(bottom, top, blend.y);
}

// Three octaves of worm noise. Each octave turns and scales the position.
float WormFractalNoise(float2 position)
{
    const float2x2 turn = float2x2(1.6, 1.2, -1.2, 1.6);
    float value = 0.5 * WormNoise(position);
    position = mul(position, turn);
    value += 0.33 * WormNoise(position);
    position = mul(position, turn);
    value += 0.17 * WormNoise(position);
    return value;
}

// (FBM(position * frequency + offset) - balance) * amplitude. Parameters: x frequency, y amplitude, z offset, w balance.
float NoiseValue(float2 position, float4 parameters)
{
    return (FractalNoise(position * parameters.x + parameters.z) - parameters.w) * parameters.y;
}

// Most levels of one noise. Must agree with StampNoise.MostLevels in StampFalloff.cs.
#define LOOGA_NOISE_LEVELS 4

// Adds the levels of an FBM noise to a sum. The levels are a uniform array of NoiseValue parameters. It is a macro, so the
// shader does not copy the array.
#define LOOGA_ADD_NOISE(sum, position, count, levels, first) \
    { \
        [loop] \
        for (int noiseLevel = 0; noiseLevel < min((int)(count), LOOGA_NOISE_LEVELS); noiseLevel++) \
        { \
            sum += NoiseValue(position, levels[(first) + noiseLevel]); \
        } \
    }

// Like NoiseValue, for the FBM, Worley and worm FBM noise types. Other types give 0.
float TypedNoiseValue(int type, float2 position, float4 parameters)
{
    // One return statement. Early returns gave "potentially uninitialized variable" warnings at the call sites.
    float2 input = position * parameters.x + parameters.z;
    float noise = parameters.w;
    if (type == LOOGA_NOISE_FBM)
    {
        noise = FractalNoise(input);
    }
    else if (type == LOOGA_NOISE_WORLEY)
    {
        noise = WorleyNoise(input);
    }
    else if (type == LOOGA_NOISE_WORM_FBM)
    {
        noise = WormFractalNoise(input);
    }
    return (noise - parameters.w) * parameters.y;
}

#endif
