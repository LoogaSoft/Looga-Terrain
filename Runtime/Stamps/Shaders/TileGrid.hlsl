#ifndef LOOGA_TILE_GRID_INCLUDED
#define LOOGA_TILE_GRID_INCLUDED

// Every stamp pass uses one position: the tile position, 0 to 1 over the exact terrain size. The outer samples of a
// heightmap, a layer map and a distance field are on the tile edge, so two tiles that touch have the same edge samples.

/// Texture UV of a tile position in a map whose outer samples are on the tile edge.
float2 GridUv(float2 tilePosition, float2 size)
{
    return (tilePosition * (size - 1.0) + 0.5) / size;
}

// GridUv(map, tilePosition) with the size of the map. A map of one texel gives its centre.
#define LOOGA_GRID_UV(Type) \
    float2 GridUv(Texture2D<Type> map, float2 tilePosition) \
    { \
        float2 size; \
        map.GetDimensions(size.x, size.y); \
        return GridUv(tilePosition, size); \
    }
LOOGA_GRID_UV(float)
LOOGA_GRID_UV(float2)
LOOGA_GRID_UV(float4)

/// Tile position of a texel of a map whose outer samples are on the tile edge.
float2 GridPosition(float2 texel, float2 size)
{
    return texel / max(size - 1.0, 1.0);
}

/// True when a stamp UV is inside the stamp or on its edge. The margin covers float error, so a stamp that ends on a tile
/// edge also changes the samples on that edge.
bool InsideStamp(float2 stampUv)
{
    return all(abs(stampUv - 0.5) <= 0.5 + 1e-5);
}

#endif
