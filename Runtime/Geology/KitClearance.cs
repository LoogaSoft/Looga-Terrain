using System.Collections.Concurrent;
using System.Collections.Generic;
using Unity.Mathematics;
using UnityEngine;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// A copy of the cave space near a place. The builders of kit rock read it on worker threads, also while the cave
    /// builds again.
    /// </summary>
    internal sealed class CaveSpace
    {
        private readonly CaveSegment[] _segments;
        private readonly float _bumpSize;

        public CaveSpace(CaveSegment[] segments, float bumpSize)
        {
            _segments = segments;
            _bumpSize = bumpSize;
        }

        public CaveSegment[] Segments => _segments;

        /// <summary>Distance to the cave space in meters, negative inside. MaxValue far from the cave.</summary>
        public float Distance(Vector3 point) => CaveField.Evaluate(_segments, point, _bumpSize, 0f, 1f);

        /// <summary>The part of the space that reaches into a box.</summary>
        public CaveSpace Near(Vector3 min, Vector3 max)
        {
            var near = new List<CaveSegment>();
            foreach (CaveSegment segment in _segments)
            {
                if (math.all(segment.BoundsMax >= (float3)min) && math.all(segment.BoundsMin <= (float3)max))
                {
                    near.Add(segment);
                }
            }
            return new CaveSpace(near.ToArray(), _bumpSize);
        }

        /// <summary>Adds the shape to a hash.</summary>
        public void AppendTo(ref Hash128 hash)
        {
            hash.Append(_bumpSize);
            hash.Append(_segments);
        }
    }

    /// <summary>
    /// The distance to a cave space on a grid, for the many tests of a build. The grid fills in blocks where the tests
    /// read it. Safe on many threads.
    /// </summary>
    internal sealed class CaveDistanceGrid
    {
        private const float Cell = 0.5f;
        private const int BlockCells = 12;
        private const int BlockPoints = BlockCells + 1;
        // Distance of points that are far from the cave, in meters.
        private const float Far = 100f;

        private readonly CaveSpace _space;
        private readonly ConcurrentDictionary<int3, float[]> _blocks = new();

        public CaveDistanceGrid(CaveSpace space)
        {
            _space = space;
        }

        public CaveSpace Space => _space;

        /// <summary>Distance to the cave space in meters, negative inside. A large value far from the cave.</summary>
        public float Distance(Vector3 point)
        {
            float3 position = (float3)point / Cell;
            int3 block = (int3)math.floor(position / BlockCells);
            float[] values = _blocks.TryGetValue(block, out float[] known) ? known : _blocks.GetOrAdd(block, Fill);
            if (values.Length == 0) return Far;
            float3 local = position - block * BlockCells;
            int3 cell = math.clamp((int3)math.floor(local), 0, BlockCells - 1);
            float3 t = local - cell;
            int index = cell.x + BlockPoints * (cell.y + BlockPoints * cell.z);
            const int up = BlockPoints;
            const int forward = BlockPoints * BlockPoints;
            float low = math.lerp(math.lerp(values[index], values[index + 1], t.x),
                math.lerp(values[index + up], values[index + up + 1], t.x), t.y);
            float high = math.lerp(math.lerp(values[index + forward], values[index + forward + 1], t.x),
                math.lerp(values[index + forward + up], values[index + forward + up + 1], t.x), t.y);
            return math.lerp(low, high, t.z);
        }

        // The values of a block, or an empty array where no cave part reaches it.
        private float[] Fill(int3 block)
        {
            float3 origin = (float3)(block * BlockCells) * Cell;
            CaveSpace near = _space.Near(origin, origin + BlockCells * Cell);
            if (near.Segments.Length == 0) return System.Array.Empty<float>();
            var values = new float[BlockPoints * BlockPoints * BlockPoints];
            for (int index = 0; index < values.Length; index++)
            {
                var offset = new float3(index % BlockPoints, index / BlockPoints % BlockPoints,
                    index / (BlockPoints * BlockPoints));
                values[index] = math.min(Far, near.Distance(origin + offset * Cell));
            }
            return values;
        }
    }

    /// <summary>
    /// The space that the kit rocks of a wall keep clear: passages with a height limit, caves, and the ground behind the rim.
    /// </summary>
    internal sealed class KitClearance
    {
        // Least distance of a rock to the cave space, in meters.
        private const float CaveMargin = 0.5f;

        public readonly IReadOnlyList<RockFaceOpening> Openings;
        // Heights of the ground that the rocks must not come out of behind the rim, or null.
        public TerrainHeightSampler RimGround;
        private readonly List<CaveDistanceGrid> _caves;

        public KitClearance(IReadOnlyList<RockFaceOpening> openings, List<CaveSpace> caves)
        {
            Openings = openings;
            _caves = caves.ConvertAll(cave => new CaveDistanceGrid(cave));
        }

        /// <summary>True when a cave part is near a rock. The other rocks need no test of their points.</summary>
        public bool HasCaveNear(Vector3 center, float radius)
        {
            float3 reach = radius;
            foreach (CaveDistanceGrid cave in _caves)
            {
                foreach (CaveSegment segment in cave.Space.Segments)
                {
                    if (math.all(segment.BoundsMax >= (float3)center - reach) &&
                        math.all(segment.BoundsMin <= (float3)center + reach)) return true;
                }
            }
            return false;
        }

        /// <summary>True when a rock at the point is in or too close to a cave.</summary>
        public bool InCave(Vector3 point)
        {
            foreach (CaveDistanceGrid cave in _caves)
            {
                if (cave.Distance(point) < CaveMargin) return true;
            }
            return false;
        }
    }
}
