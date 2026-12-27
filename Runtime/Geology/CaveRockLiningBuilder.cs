using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Mathematics;
using UnityEngine;
using Random = System.Random;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// Places the rocks of a cave lining. Sample points lie on the walls and the roof of the cave outline, not on the
    /// floor. Large rocks go first and cover as many new points as possible. Smaller rocks then close what is left. The
    /// front of each rock stands on the outline, and no part of a rock reaches farther into the cave than the limit.
    /// </summary>
    internal static class CaveRockLiningBuilder
    {
        // Distance of the sample points on the outline, in meters.
        private const float Spacing = 0.5f;
        // A surface whose way into the air points up more than this is floor.
        private const float FloorFacing = 0.6f;
        // A surface whose way into the air is flatter than this is a wall. Its rocks stay upright.
        private const float WallFacing = 0.6f;
        // Rocks tested for one place.
        private const int Attempts = 96;
        // A place this close to one where no rock fits is not tested again with the same sizes, in meters.
        private const float FailedReach = 1.25f;
        // Surface points of a rock that a test reads.
        private const int TestPoints = 220;
        // Steps of the search for the depth of a rock.
        private const int DepthSteps = 6;
        // Share of the front of a rock that can pass the reach limit, and how far, in meters.
        private const float PastShare = 0.02f;
        private const float PastReach = 0.25f;
        // Least terrain above a rock, in meters.
        private const float GroundCover = 0.3f;
        // The rock must cover this distance around a sample point too, so the rocks overlap where they meet, in meters.
        private const float CoverMargin = 0.3f;
        // Least rock behind the front at a covered point, and least space to the generated wall behind it, in meters.
        private const float LeastDepth = 0.4f;
        private const float WallSpace = 0.2f;
        // A place with less space for a rock keeps the generated wall, in meters.
        private const float LeastSpace = 0.7f;
        // Scores: an area that is already covered, the front far behind the outline, and the same side of a rock nearby.
        private const float OverlapCost = 0.25f;
        private const float RecessCost = 0.6f;
        private const float RepeatCost = 0.4f;
        // Least new area of a large rock as a share of its size squared, and of a small rock in square meters. A large rock
        // that mostly lies behind others still beats several small ones.
        private const float LargeGain = 0.05f;
        private const float SmallGain = 1.5f;

        private struct Sample
        {
            public Vector3 Position;
            public Vector3 Air;
            public float Lining;
            public bool Covered;
        }

        // Front and back depth of a view on its XY cells.
        private sealed class DepthMap
        {
            public CliffWallKitPiece.View View;
            public Vector2 Min;
            public int Width;
            public int Height;
            public float[] Front;
            public float[] Back;
            public float Middle;

            public DepthMap(CliffWallKitPiece.View view)
            {
                View = view;
                Min = new Vector2(float.MaxValue, float.MaxValue);
                var max = new Vector2(float.MinValue, float.MinValue);
                var depths = new float[view.Front.Length];
                for (int index = 0; index < view.Front.Length; index++)
                {
                    Min = Vector2.Min(Min, view.Front[index]);
                    max = Vector2.Max(max, view.Front[index]);
                    depths[index] = view.Front[index].z;
                }
                Array.Sort(depths);
                Middle = depths.Length > 0 ? depths[depths.Length / 2] : 0f;
                Width = Mathf.RoundToInt((max.x - Min.x) / view.Cell) + 1;
                Height = Mathf.RoundToInt((max.y - Min.y) / view.Cell) + 1;
                Front = new float[Width * Height];
                Back = new float[Width * Height];
                Array.Fill(Front, float.NaN);
                for (int index = 0; index < view.Front.Length; index++)
                {
                    int cell = Cell(view.Front[index].x, view.Front[index].y);
                    Front[cell] = view.Front[index].z;
                    Back[cell] = view.Back[index].z;
                }
            }

            private int Cell(float x, float y)
            {
                int column = Mathf.RoundToInt((x - Min.x) / View.Cell);
                int row = Mathf.RoundToInt((y - Min.y) / View.Cell);
                return column < 0 || row < 0 || column >= Width || row >= Height ? -1 : column + row * Width;
            }

            public bool TryRead(float x, float y, out float front, out float back)
            {
                int cell = Cell(x, y);
                front = cell >= 0 ? Front[cell] : float.NaN;
                back = cell >= 0 ? Back[cell] : 0f;
                return !float.IsNaN(front);
            }
        }

        private sealed class Rock
        {
            public CliffWallKitPiece Piece;
            public DepthMap Map;
            public Vector3 Position;
            public Quaternion Frame;
            public float Scale;
            public float Score = float.MinValue;
            public float NewArea;
        }

        // The data that all tests read. The tests of one place run on many threads.
        private sealed class Context
        {
            public CaveDistanceGrid Cave;
            public CaveRockLining Settings;
            public TerrainHeightSampler Terrain;
            public Sample[] Samples;
            public Dictionary<long, List<int>> Cells;
            public List<(CliffWallKitPiece Piece, DepthMap[] Walls, DepthMap[] Roofs)> Pieces;
            public readonly List<Rock> Placed = new();
        }

        /// <summary>Adds the rocks of the cave parts with a lining depth.</summary>
        /// <returns>The share of the walls and the roof that the rocks cover, from 0 to 1.</returns>
        internal static float Build(CaveSpace cave, CaveRockLining settings, List<CliffWallKitPiece> pieces,
            TerrainHeightSampler terrain, List<CliffWallKitBuilder.Placement> result, CancellationToken cancel = default)
        {
            var context = new Context
            {
                Cave = new CaveDistanceGrid(cave), Settings = settings, Terrain = terrain, Samples = FindSamples(cave, terrain),
                Cells = new Dictionary<long, List<int>>(), Pieces = new()
            };
            if (context.Samples.Length == 0 || pieces.Count == 0) return 0f;
            for (int index = 0; index < context.Samples.Length; index++)
            {
                long key = CellKey(context.Samples[index].Position);
                if (!context.Cells.TryGetValue(key, out List<int> list)) context.Cells.Add(key, list = new List<int>());
                list.Add(index);
            }
            foreach (CliffWallKitPiece piece in pieces)
            {
                DepthMap[] roofs = Array.ConvertAll(piece.Views, view => new DepthMap(view));
                DepthMap[] walls = piece.Uprights.Length > 0
                    ? Array.ConvertAll(piece.Uprights, view => new DepthMap(view))
                    : roofs;
                context.Pieces.Add((piece, walls, roofs));
            }
            Fill(context, settings.BlockScale, true, cancel);
            Fill(context, settings.FillScale, false, cancel);
            foreach (Rock rock in context.Placed)
            {
                result.Add(new CliffWallKitBuilder.Placement
                {
                    Prefab = rock.Piece.Prefab, Position = rock.Position,
                    Rotation = rock.Frame * rock.Map.View.Rotation, Scale = rock.Scale
                });
            }
            int covered = 0;
            foreach (Sample sample in context.Samples)
            {
                if (sample.Covered) covered++;
            }
            return covered / (float)context.Samples.Length;
        }

        #region Samples
        // One point for each cell of the grid that the walls and the roof of a lined part cross.
        private static Sample[] FindSamples(CaveSpace cave, TerrainHeightSampler terrain)
        {
            var found = new Dictionary<long, Sample>();
            var tested = new HashSet<long>();
            foreach (CaveSegment segment in cave.Segments)
            {
                if (segment.Lining <= 0f) continue;
                CaveSpace near = cave.Near(segment.BoundsMin, segment.BoundsMax);
                int3 low = (int3)math.floor(segment.BoundsMin / Spacing);
                int3 high = (int3)math.ceil(segment.BoundsMax / Spacing);
                for (int z = low.z; z <= high.z; z++)
                {
                    for (int y = low.y; y <= high.y; y++)
                    {
                        for (int x = low.x; x <= high.x; x++)
                        {
                            Vector3 point = new Vector3(x, y, z) * Spacing;
                            if (math.abs(CaveField.Segment(segment, point, out _)) > Spacing + segment.NoiseAmplitude ||
                                !tested.Add(Key(new int3(x, y, z)))) continue;
                            if (TrySample(cave, near, terrain, point, out Sample sample))
                            {
                                found.TryAdd(Key((int3)math.round((float3)sample.Position / Spacing)), sample);
                            }
                        }
                    }
                }
            }
            var samples = new List<KeyValuePair<long, Sample>>(found);
            samples.Sort((a, b) => a.Key.CompareTo(b.Key));
            return samples.ConvertAll(entry => entry.Value).ToArray();
        }

        // Moves a point to the nearest place of the cave outline. False on a floor, on a part without a lining and close to
        // the terrain surface.
        private static bool TrySample(CaveSpace cave, CaveSpace near, TerrainHeightSampler terrain, Vector3 point,
            out Sample sample)
        {
            sample = default;
            Vector3 air = Vector3.zero;
            for (int step = 0; step < 3; step++)
            {
                float distance = near.Distance(point);
                if (step == 0 && Mathf.Abs(distance) > Spacing) return false;
                air = AirDirection(near, point);
                if (air == Vector3.zero) return false;
                point += air * distance;
            }
            if (Mathf.Abs(near.Distance(point)) > 0.1f || air.y > FloorFacing) return false;
            float nearest = float.MaxValue;
            float lining = 0f;
            foreach (CaveSegment segment in near.Segments)
            {
                float distance = CaveField.Segment(segment, point, out _);
                if (distance >= nearest) continue;
                nearest = distance;
                lining = segment.Lining;
            }
            if (lining <= 0f) return false;
            // The generated wall does not move back there.
            if (terrain.TrySampleHeight(point.x, point.z, out float ground) && ground - point.y < lining + 1.5f) return false;
            lining = Mathf.Min(lining, SpaceBehind(cave, point, air, lining));
            if (lining < LeastSpace) return false;
            sample = new Sample { Position = point, Air = air, Lining = lining };
            return true;
        }

        // Space for the rocks behind the outline. It is less where another cave part lies close behind the wall, because
        // the generated rock stays between the two.
        private static float SpaceBehind(CaveSpace cave, Vector3 point, Vector3 air, float lining)
        {
            const float step = 0.25f;
            for (float behind = step; behind <= 2f * lining + CaveField.LiningBetween; behind += step)
            {
                float distance = cave.Distance(point - air * behind);
                if (distance < behind * 0.6f - 0.1f) return (behind + distance - CaveField.LiningBetween) * 0.5f;
            }
            return lining;
        }

        private static Vector3 AirDirection(CaveSpace cave, Vector3 point)
        {
            const float step = 0.15f;
            var gradient = new Vector3(
                cave.Distance(point + Vector3.right * step) - cave.Distance(point - Vector3.right * step),
                cave.Distance(point + Vector3.up * step) - cave.Distance(point - Vector3.up * step),
                cave.Distance(point + Vector3.forward * step) - cave.Distance(point - Vector3.forward * step));
            return -gradient.normalized;
        }

        private static long Key(int3 cell)
        {
            return (cell.x + (1L << 20) & 0x1fffff) << 42 | (cell.y + (1L << 20) & 0x1fffff) << 21 |
                   cell.z + (1L << 20) & 0x1fffff;
        }

        // Cells of the sample search, in meters.
        private const float SearchCell = 3f;

        private static long CellKey(Vector3 point) => Key((int3)math.floor((float3)point / SearchCell));
        #endregion

        #region Rocks
        // Visits the open samples in a fixed random order, and puts the best of many tested rocks at each.
        private static void Fill(Context context, Vector2 scales, bool large, CancellationToken cancel)
        {
            Sample[] samples = context.Samples;
            var order = new int[samples.Length];
            var keys = new uint[samples.Length];
            for (int index = 0; index < order.Length; index++)
            {
                order[index] = index;
                // The order depends on the place, so a change of one part keeps the rocks of the others.
                keys[index] = Hash(context.Settings.Seed, samples[index].Position, large ? 1 : 2);
            }
            Array.Sort(keys, order);
            var failed = new List<Vector3>();
            var options = new ParallelOptions { MaxDegreeOfParallelism = Mathf.Max(1, Environment.ProcessorCount / 2) };
            foreach (int start in order)
            {
                if (cancel.IsCancellationRequested || context.Placed.Count >= context.Settings.MaximumRocks) return;
                if (samples[start].Covered || failed.Exists(place =>
                        (place - samples[start].Position).sqrMagnitude < FailedReach * FailedReach)) continue;
                var tests = new Rock[Attempts];
                uint seed = Hash(context.Settings.Seed, samples[start].Position, large ? 3 : 4);
                Parallel.For(0, Attempts, options, attempt =>
                {
                    var random = new Random((int)((seed + (uint)attempt * 7919u) & 0x7fffffff));
                    tests[attempt] = Test(context, samples[start], scales, large, random);
                });
                Rock best = null;
                foreach (Rock test in tests)
                {
                    if (test != null && (best == null || test.Score > best.Score)) best = test;
                }
                if (best == null)
                {
                    failed.Add(samples[start].Position);
                    continue;
                }
                Cover(context, best, true, out _, out _, out _);
                context.Placed.Add(best);
            }
        }

        // One rock with a random side, size and turn near the sample. Null when it does not fit or adds too little.
        private static Rock Test(Context context, in Sample sample, Vector2 scales, bool large, Random random)
        {
            CaveRockLining settings = context.Settings;
            (CliffWallKitPiece piece, DepthMap[] walls, DepthMap[] roofs) = context.Pieces[random.Next(context.Pieces.Count)];
            bool wall = Mathf.Abs(sample.Air.y) < WallFacing;
            DepthMap[] maps = wall ? walls : roofs;
            DepthMap map = maps[random.Next(maps.Length)];
            float scale = Mathf.Lerp(scales.x, scales.y, (float)random.NextDouble());
            Vector3 up = wall
                ? Vector3.up
                : Quaternion.Euler(0f, 360f * (float)random.NextDouble(), 0f) * Vector3.forward;
            float roll = Signed(random) * settings.Tilt + (random.NextDouble() < 0.5 ? 180f : 0f);
            Quaternion frame = Quaternion.LookRotation(sample.Air, up) *
                               Quaternion.Euler(Signed(random) * settings.Tilt, Signed(random) * settings.Turn, roll);
            // The sample lies anywhere in the middle part of the front.
            var size = new Vector2(map.Width, map.Height) * map.View.Cell;
            Vector2 target = map.Min + size * 0.5f + new Vector2(Signed(random) * size.x, Signed(random) * size.y) * 0.32f;
            Vector3 forward = frame * Vector3.forward;
            Vector3 position = sample.Position - frame * new Vector3(target.x, target.y, map.Middle) * scale;

            Vector3[] front = map.View.Front;
            Vector3[] back = map.View.Back;
            int stride = Mathf.Max(1, front.Length / TestPoints);
            var reaches = new List<float>(TestPoints * 2);
            float limit = settings.Reach;
            bool fits = false;
            for (int step = 0; step < DepthSteps && !fits; step++)
            {
                reaches.Clear();
                for (int point = 0; point < front.Length; point += stride)
                {
                    reaches.Add(-context.Cave.Distance(position + frame * front[point] * scale));
                }
                reaches.Sort();
                float past = reaches[(int)((reaches.Count - 1) * (1f - PastShare))] - limit;
                float move = Mathf.Max(past, reaches[^1] - limit - PastReach);
                fits = Mathf.Abs(move) < 0.05f;
                position -= forward * move;
            }
            // The rock must leave all other passages, floors and the terrain surface free too.
            for (int point = 0; point < front.Length; point += stride)
            {
                Vector3 frontPoint = position + frame * front[point] * scale;
                Vector3 backPoint = position + frame * back[point] * scale;
                int steps = Mathf.Max(1, Mathf.CeilToInt(Vector3.Distance(frontPoint, backPoint) / 1.5f));
                for (int step = 0; step <= steps; step++)
                {
                    Vector3 inside = Vector3.Lerp(frontPoint, backPoint, step / (float)steps);
                    if (-context.Cave.Distance(inside) > limit + PastReach + 0.05f) return null;
                    if (context.Terrain.TrySampleHeight(inside.x, inside.z, out float ground) &&
                        ground - inside.y < GroundCover) return null;
                }
            }

            var rock = new Rock { Piece = piece, Map = map, Position = position, Frame = frame, Scale = scale };
            Cover(context, rock, false, out float fresh, out float repeat, out float recess);
            float mean = piece.Longest * scale;
            if (fresh < (large ? mean * mean * LargeGain : SmallGain)) return null;
            float same = 0f;
            foreach (Rock other in context.Placed)
            {
                if (other.Map.View != map.View) continue;
                same = Mathf.Max(same, 1f - Vector3.Distance(other.Position, position) / Mathf.Max(0.1f, settings.RepeatDistance));
            }
            rock.NewArea = fresh;
            rock.Score = fresh - OverlapCost * repeat - RecessCost * recess - RepeatCost * fresh * Mathf.Max(0f, same);
            return rock;
        }

        // Finds the samples behind the front of a rock. Recess is the area times the share of the lining depth in front of
        // the rock.
        private static void Cover(Context context, Rock rock, bool mark, out float fresh, out float repeat, out float recess)
        {
            fresh = 0f;
            repeat = 0f;
            recess = 0f;
            const float area = Spacing * Spacing;
            float radius = rock.Piece.Longest * rock.Scale;
            Quaternion toRock = Quaternion.Inverse(rock.Frame);
            Vector3 forward = rock.Frame * Vector3.forward;
            int3 low = (int3)math.floor(((float3)rock.Position - radius) / SearchCell);
            int3 high = (int3)math.floor(((float3)rock.Position + radius) / SearchCell);
            for (int z = low.z; z <= high.z; z++)
            {
                for (int y = low.y; y <= high.y; y++)
                {
                    for (int x = low.x; x <= high.x; x++)
                    {
                        if (!context.Cells.TryGetValue(Key(new int3(x, y, z)), out List<int> list)) continue;
                        foreach (int index in list)
                        {
                            ref Sample sample = ref context.Samples[index];
                            if (Vector3.Dot(sample.Air, forward) < 0.35f) continue;
                            if (!IsBehind(rock, toRock * (sample.Position - rock.Position), sample.Lining, out float depth))
                            {
                                continue;
                            }
                            if (sample.Covered)
                            {
                                repeat += area;
                                continue;
                            }
                            fresh += area;
                            recess += area * Mathf.Clamp01(depth / sample.Lining);
                            if (mark) sample.Covered = true;
                        }
                    }
                }
            }
        }

        // True when the rock closes the view at a sample and a little around it. The depth is the distance of the front
        // behind the outline.
        private static bool IsBehind(Rock rock, Vector3 local, float lining, out float depth)
        {
            depth = 0f;
            for (int corner = 0; corner < 5; corner++)
            {
                float x = local.x + (corner == 1 ? CoverMargin : corner == 2 ? -CoverMargin : 0f);
                float y = local.y + (corner == 3 ? CoverMargin : corner == 4 ? -CoverMargin : 0f);
                if (!rock.Map.TryRead(x / rock.Scale, y / rock.Scale, out float front, out float back)) return false;
                float behind = local.z - front * rock.Scale;
                if (behind > lining - WallSpace || (front - back) * rock.Scale < LeastDepth) return false;
                // The rock lies in front of the outline here, for example at a corner of the cave.
                if (local.z < back * rock.Scale) return false;
                if (corner == 0) depth = Mathf.Max(0f, behind);
            }
            return true;
        }

        private static float Signed(Random random) => 2f * (float)random.NextDouble() - 1f;

        private static uint Hash(int seed, Vector3 position, int salt)
        {
            int3 cell = (int3)math.round((float3)position / Spacing);
            return math.hash(new uint4((uint)cell.x, (uint)cell.y, (uint)cell.z, (uint)(seed * 31 + salt)));
        }
        #endregion
    }
}
