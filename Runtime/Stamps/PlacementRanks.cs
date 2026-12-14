using Unity.Mathematics;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps
{
    /// <summary>
    /// The world grid and the rank map of the Blue Noise candidate layout (<see cref="CandidateLayout.BlueNoise"/>).
    /// Each world cell has one candidate. The rank map gives each cell a rank. The cells with a rank below k form an
    /// even blue-noise set for each k, so a weight threshold keeps evenly spaced candidates at each weight.
    /// </summary>
    internal static class PlacementRanks
    {
        /// <summary>Width and height of the rank map in cells. The map repeats after this many cells.</summary>
        internal const int Size = 256;

        /// <summary>Name of the rank map in a Resources folder: an R16 texture, rank = value x 65535.</summary>
        internal const string ResourceName = "LoogaPlacementRanks";

        // 512 candidates for each square kilometre at density 1, as the MicroVerse layout: 1000 m / sqrt(512).
        private const double CellSizeAtDensity1 = 44.194173824159222;

        private static Texture2D _map;

        /// <summary>The rank map, or null when it is missing.</summary>
        internal static Texture2D Map => _map ? _map : _map = Resources.Load<Texture2D>(ResourceName);

        /// <summary>The cell size in metres for a stamp density: 512 x density^2 cells for each square kilometre.</summary>
        internal static double CellSize(float density) => CellSizeAtDensity1 / density;

        /// <summary>
        /// The rank map transform of a stamp seed: x, y = offset in cells, z = symmetry (bit 0 swaps the axes, bit 1
        /// mirrors x, bit 2 mirrors z). Stamps with other seeds then read other parts of the map.
        /// </summary>
        internal static Vector3Int Transform(uint seed)
        {
            uint hash = Mix(seed ^ 0x9E3779B9u);
            return new Vector3Int((int)(hash & 255u), (int)((hash >> 8) & 255u), (int)((hash >> 16) & 7u));
        }

        /// <summary>
        /// Mixes the bits of a value (lowbias32, C. Wellons). math.hash of a vector is only a weighted sum, so near values
        /// get near hashes; mix such a hash before an order or a pick reads it.
        /// </summary>
        internal static uint Mix(uint value)
        {
            value ^= value >> 16;
            value *= 0x7FEB352Du;
            value ^= value >> 15;
            value *= 0x846CA68Bu;
            value ^= value >> 16;
            return value;
        }
    }
}
