using System;
using System.Collections.Generic;
using UnityEngine;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// Finds the gaps between the rocks of a kit formation that look like caves: open space under a rock, and narrow slots
    /// between rocks. It keeps a coarse volume of the formation. Each rock fills its columns from its lowest to its highest
    /// surface, because the kit rocks have no holes.
    /// </summary>
    internal sealed class RockKitVoids
    {
        private const float MinimumCell = 1f;
        private const int MaximumCells = 160;
        private const float MinimumLevel = 1f;
        private const int MaximumLevels = 48;
        // Distance in meters over which a gap looks for rock around it.
        private const float WallReach = 7f;
        private const int Directions = 8;
        // Directions with rock that make a gap a slot, and a gap with rock above it a cave.
        private const int SlotWalls = 6;
        private const int CaveWalls = 3;
        // Height in meters above a gap in which rock counts as a roof.
        private const float RoofReach = 8f;
        // Height above the ground that stays open, in meters.
        private const float GroundGap = 0.3f;
        // Cost of filled space that is no gap, against the gain of a filled gap.
        private const float OpenCost = 0.55f;
        // Radius of the rock of a candidate on the ground, as a share of its width.
        private const float FillRadius = 0.42f;

        private readonly Vector2 _start;
        private readonly float _cell;
        private readonly float _level;
        private readonly float _bottom;
        private readonly int _columns;
        private readonly int _rows;
        private readonly int _levels;
        private readonly float[] _ground;
        private readonly bool[] _solid;
        private readonly bool[] _void;
        // Gap cells and other open cells from the bottom up to each cell.
        private readonly int[] _voidSum;
        private readonly int[] _openSum;
        // Columns that a rock already got.
        private readonly bool[] _used;
        private readonly int _reach;
        private readonly int _roof;
        private readonly Vector2Int[] _steps = new Vector2Int[Directions];
        private float[] _low;
        private float[] _high;

        /// <summary>The volume of the gaps, in cubic meters.</summary>
        public float VoidVolume
        {
            get
            {
                int count = 0;
                foreach (bool value in _void)
                {
                    if (value) count++;
                }
                return count * _cell * _cell * _level;
            }
        }

        public RockKitVoids(Vector2 min, Vector2 max, float top, IRockFaceGroundReader ground)
        {
            Vector2 size = max - min;
            _start = min;
            _cell = Mathf.Max(MinimumCell, Mathf.Max(size.x, size.y) / MaximumCells);
            _columns = Mathf.CeilToInt(size.x / _cell) + 1;
            _rows = Mathf.CeilToInt(size.y / _cell) + 1;
            _ground = new float[_columns * _rows];
            float bottom = float.MaxValue;
            for (int index = 0; index < _ground.Length; index++)
            {
                Vector2 point = Point(index);
                _ground[index] = ground.TrySampleHeight(point.x, point.y, out float height) ? height : float.NaN;
                if (!float.IsNaN(_ground[index])) bottom = Mathf.Min(bottom, height);
            }
            _bottom = bottom == float.MaxValue ? 0f : bottom;
            _level = Mathf.Max(MinimumLevel, (top - _bottom) / MaximumLevels);
            _levels = Mathf.Clamp(Mathf.CeilToInt((top - _bottom) / _level), 1, MaximumLevels);
            _solid = new bool[_ground.Length * _levels];
            _void = new bool[_solid.Length];
            _voidSum = new int[_solid.Length];
            _openSum = new int[_solid.Length];
            _used = new bool[_ground.Length];
            _reach = Mathf.Max(2, Mathf.RoundToInt(WallReach / _cell));
            _roof = Mathf.Max(1, Mathf.RoundToInt(RoofReach / _level));
            for (int direction = 0; direction < Directions; direction++)
            {
                float angle = direction * 2f * Mathf.PI / Directions;
                _steps[direction] = new Vector2Int(Mathf.RoundToInt(Mathf.Cos(angle)), Mathf.RoundToInt(Mathf.Sin(angle)));
            }
        }

        /// <summary>Adds a rock to the volume.</summary>
        public void Add(CliffWallKitPiece piece, Vector3 position, Quaternion rotation, float scale)
        {
            _low ??= new float[_ground.Length];
            _high ??= new float[_ground.Length];
            Array.Fill(_low, float.MaxValue);
            Array.Fill(_high, float.MinValue);
            Vector3[] corners = piece.Corners;
            for (int index = 0; index + 2 < corners.Length; index += 3)
            {
                Rasterize(position + rotation * (corners[index] * scale), position + rotation * (corners[index + 1] * scale),
                    position + rotation * (corners[index + 2] * scale));
            }
            for (int index = 0; index < _ground.Length; index++)
            {
                if (_high[index] < _low[index]) continue;
                int first = Mathf.Max(0, Mathf.CeilToInt((_low[index] - _bottom) / _level - 0.5f));
                int last = Mathf.Min(_levels - 1, Mathf.FloorToInt((_high[index] - _bottom) / _level - 0.5f));
                for (int level = first; level <= last; level++)
                {
                    _solid[index + level * _ground.Length] = true;
                }
            }
        }

        /// <summary>Finds the gaps in the whole volume, or near a rock that was added.</summary>
        public void Find(Vector2? near = null, float radius = 0f)
        {
            int x0 = 0;
            int x1 = _columns - 1;
            int y0 = 0;
            int y1 = _rows - 1;
            if (near.HasValue)
            {
                int cells = Mathf.CeilToInt(radius / _cell) + _reach + 1;
                int x = Mathf.RoundToInt((near.Value.x - _start.x) / _cell);
                int y = Mathf.RoundToInt((near.Value.y - _start.y) / _cell);
                x0 = Mathf.Max(x0, x - cells);
                x1 = Mathf.Min(x1, x + cells);
                y0 = Mathf.Max(y0, y - cells);
                y1 = Mathf.Min(y1, y + cells);
            }
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    int column = x + y * _columns;
                    int voids = 0;
                    int open = 0;
                    for (int level = 0; level < _levels; level++)
                    {
                        int voxel = column + level * _ground.Length;
                        _void[voxel] = IsVoid(x, y, level);
                        if (_void[voxel]) voids++;
                        else if (!_solid[voxel] && Height(level) >= _ground[column] + GroundGap) open++;
                        _voidSum[voxel] = voids;
                        _openSum[voxel] = open;
                    }
                }
            }
        }

        /// <summary>
        /// The place where a rock of a width fills the most gap for the least other space. Returns false when no place
        /// fills the least volume.
        /// </summary>
        public bool TryFindFill(float width, float leastVolume, out Vector2 point, out float top)
        {
            point = default;
            top = 0f;
            float volume = _cell * _cell * _level;
            int reach = Mathf.Max(1, Mathf.RoundToInt(width * FillRadius / _cell));
            int limit = reach * reach;
            float best = 0f;
            int bestColumn = -1;
            for (int y = 0; y < _rows; y++)
            {
                for (int x = 0; x < _columns; x++)
                {
                    int column = x + y * _columns;
                    int highest = HighestVoid(column);
                    if (highest < 0 || _used[column]) continue;

                    int voids = 0;
                    int open = 0;
                    for (int offsetY = -reach; offsetY <= reach; offsetY++)
                    {
                        for (int offsetX = -reach; offsetX <= reach; offsetX++)
                        {
                            if (offsetX * offsetX + offsetY * offsetY > limit) continue;
                            int nearX = x + offsetX;
                            int nearY = y + offsetY;
                            if (nearX < 0 || nearX >= _columns || nearY < 0 || nearY >= _rows)
                            {
                                open += highest;
                                continue;
                            }
                            int near = nearX + nearY * _columns;
                            if (float.IsNaN(_ground[near])) continue;
                            int voxel = near + highest * _ground.Length;
                            voids += _voidSum[voxel];
                            open += _openSum[voxel];
                        }
                    }
                    float score = voids - OpenCost * open;
                    if (score <= best || voids * volume < leastVolume) continue;
                    best = score;
                    bestColumn = column;
                    point = Point(column);
                    top = Height(highest) + 0.5f * _level;
                }
            }
            if (bestColumn < 0) return false;
            _used[bestColumn] = true;
            return true;
        }

        private bool IsVoid(int x, int y, int level)
        {
            int column = x + y * _columns;
            int voxel = column + level * _ground.Length;
            if (_solid[voxel] || float.IsNaN(_ground[column]) || Height(level) < _ground[column] + GroundGap) return false;

            int walls = 0;
            foreach (Vector2Int step in _steps)
            {
                for (int distance = 1; distance <= _reach; distance++)
                {
                    int nearX = x + step.x * distance;
                    int nearY = y + step.y * distance;
                    if (nearX < 0 || nearX >= _columns || nearY < 0 || nearY >= _rows) break;
                    int near = nearX + nearY * _columns;
                    bool hill = !float.IsNaN(_ground[near]) && Height(level) < _ground[near];
                    if (!_solid[near + level * _ground.Length] && !hill) continue;
                    walls++;
                    break;
                }
            }
            if (walls >= SlotWalls) return true;
            if (walls < CaveWalls) return false;
            for (int above = level + 1; above <= Mathf.Min(_levels - 1, level + _roof); above++)
            {
                if (_solid[column + above * _ground.Length]) return true;
            }
            return false;
        }

        private int HighestVoid(int column)
        {
            for (int level = _levels - 1; level >= 0; level--)
            {
                if (_void[column + level * _ground.Length]) return level;
            }
            return -1;
        }

        private float Height(int level) => _bottom + (level + 0.5f) * _level;

        private Vector2 Point(int column) => _start + new Vector2(column % _columns, column / _columns) * _cell;

        // Lowest and highest surface of a triangle in each column.
        private void Rasterize(Vector3 a, Vector3 b, Vector3 c)
        {
            float ax = (a.x - _start.x) / _cell;
            float ay = (a.z - _start.y) / _cell;
            float bx = (b.x - _start.x) / _cell;
            float by = (b.z - _start.y) / _cell;
            float cx = (c.x - _start.x) / _cell;
            float cy = (c.z - _start.y) / _cell;
            float area = (bx - ax) * (cy - ay) - (cx - ax) * (by - ay);
            if (Mathf.Abs(area) < 1e-6f) return;
            int x0 = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(ax, Mathf.Min(bx, cx))));
            int x1 = Mathf.Min(_columns - 1, Mathf.FloorToInt(Mathf.Max(ax, Mathf.Max(bx, cx))));
            int y0 = Mathf.Max(0, Mathf.CeilToInt(Mathf.Min(ay, Mathf.Min(by, cy))));
            int y1 = Mathf.Min(_rows - 1, Mathf.FloorToInt(Mathf.Max(ay, Mathf.Max(by, cy))));
            for (int y = y0; y <= y1; y++)
            {
                for (int x = x0; x <= x1; x++)
                {
                    float weightA = ((bx - x) * (cy - y) - (cx - x) * (by - y)) / area;
                    float weightB = ((cx - x) * (ay - y) - (ax - x) * (cy - y)) / area;
                    float weightC = 1f - weightA - weightB;
                    if (weightA < 0f || weightB < 0f || weightC < 0f) continue;
                    float height = a.y * weightA + b.y * weightB + c.y * weightC;
                    int column = x + y * _columns;
                    _low[column] = Mathf.Min(_low[column], height);
                    _high[column] = Mathf.Max(_high[column], height);
                }
            }
        }
    }
}
