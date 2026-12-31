using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using Unity.Burst;
using Unity.Collections;
using Unity.Collections.LowLevel.Unsafe;
using Unity.Mathematics;
using UnityEngine;
using Random = Unity.Mathematics.Random;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// Places the rocks of a cave lining. Sample points lie on the walls and the roof of the cave outline, not on the
    /// floor. Large rocks go first and cover as many new points as possible. Smaller rocks then close what is left. The
    /// front of each rock stands on the outline, and no part of a rock reaches farther into the cave than the limit.
    /// </summary>
    /// <remarks>
    /// The rocks go in one after the other, because each covers points for the next. The tests of one place run on many
    /// threads in Burst code. The same input always gives the same rocks.
    /// </remarks>
    [BurstCompile]
    internal static unsafe class CaveRockLiningBuilder
    {
        // Distance of the sample points on the outline, and of the points of the distance grid, in meters.
        private const float Spacing = 0.5f;
        // Cells along a side of a block of the distance grid. A block also has the first points of the next blocks.
        private const int BlockCells = 12;
        private const int BlockPoints = BlockCells + 1;
        private const int BlockValues = BlockPoints * BlockPoints * BlockPoints;
        private const float BlockSize = BlockCells * Spacing;
        // Distance of points that are far from the cave, and height of ground that is not known, in meters.
        private const float Far = 100f;
        private const float NoGround = 1e6f;
        // A surface whose way into the air points up more than this is floor.
        private const float FloorFacing = 0.6f;
        // A surface whose way into the air is flatter than this is a wall. Its rocks stay upright.
        private const float WallFacing = 0.6f;
        // Rocks tested for one place, and how many of them one thread takes at a time.
        private const int Attempts = 96;
        private const int AttemptBatch = 8;
        // A place this close to one where no rock fits is not tested again with the same sizes, in meters.
        private const float FailedReach = 1.25f;
        // Surface points of a rock that a test reads. The test reads less than twice as many.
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
        // Cells of the sample search, in meters.
        private const float SearchCell = 3f;

        private struct Sample
        {
            public float3 Position;
            public float3 Air;
            public float Lining;
            public bool Covered;
            // No rock of the current sizes fits near it.
            public bool Failed;
        }

        // A side of a rock: its test points, and the front and back depth on its XY cells.
        private struct Side
        {
            public float3* Front;
            public float3* Back;
            public int Points;
            public float* FrontDepth;
            public float* BackDepth;
            public float2 Min;
            public int2 Size;
            public float Cell;
            public float Middle;
            public float Longest;
        }

        // The sides that a piece shows on walls and on roofs.
        private struct Piece
        {
            public int2 Walls;
            public int2 Roofs;
        }

        private struct Rock
        {
            public int Side;
            public float3 Position;
            public quaternion Frame;
            public float Scale;
            public float Score;
        }

        // A box of cells in the world.
        private struct Box
        {
            public int3 First;
            public int3 Count;

            public readonly int Length => Count.x * Count.y * Count.z;

            public static Box Around(float3 min, float3 max, float cell)
            {
                int3 first = (int3)math.floor(min / cell);
                return new Box { First = first, Count = (int3)math.floor(max / cell) - first + 1 };
            }

            public readonly int Index(int3 cell)
            {
                cell -= First;
                return cell.x + Count.x * (cell.y + Count.y * cell.z);
            }

            public readonly int3 Cell(int index)
            {
                return First + new int3(index % Count.x, index / Count.x % Count.y, index / (Count.x * Count.y));
            }
        }

        // The data that all tests read.
        private struct Scene
        {
            public CaveSegment* Segments;
            public int SegmentCount;
            public float BumpSize;
            public float Behind;
            // The distance to the cave space. Blocks has the place of each block in Distances, or -1 far from the cave.
            public Box Blocks;
            public int* BlockPlaces;
            public float* Distances;
            // Terrain heights with the same spacing.
            public int2 GroundFirst;
            public int2 GroundSize;
            public float* Ground;
            // The samples in the order of their search cells. The samples of a cell are from its start to the next start.
            public Sample* Samples;
            public int SampleCount;
            public Box Cells;
            public int* CellStarts;
            public Piece* Pieces;
            public int PieceCount;
            public Side* Sides;
            public Rock* Placed;
            public int PlacedCount;
            public float2 Scales;
            public bool Large;
            public float Reach;
            public float Tilt;
            public float Turn;
            public float RepeatDistance;

            // Distance to the cave space in meters, negative inside. A large value far from the cave.
            public readonly float Distance(float3 point)
            {
                float3 position = (point - (float3)Blocks.First * BlockSize) / Spacing;
                var cell = (int3)math.floor(position);
                if (math.any(cell < 0) || math.any(cell >= Blocks.Count * BlockCells)) return Far;
                int3 block = cell / BlockCells;
                int place = BlockPlaces[Blocks.Index(block + Blocks.First)];
                if (place < 0) return Far;
                float3 t = position - cell;
                int3 local = cell - block * BlockCells;
                float* value = Distances + (long)place * BlockValues +
                    (local.x + BlockPoints * (local.y + BlockPoints * local.z));
                const int up = BlockPoints;
                const int forward = BlockPoints * BlockPoints;
                float4 near = new(value[0], value[up], value[forward], value[forward + up]);
                float4 far = new(value[1], value[up + 1], value[forward + 1], value[forward + up + 1]);
                float4 x = math.lerp(near, far, t.x);
                float2 y = math.lerp(x.xz, x.yw, t.y);
                return math.lerp(y.x, y.y, t.z);
            }

            public readonly float GroundHeight(float2 point)
            {
                float2 position = point / Spacing - GroundFirst;
                var cell = (int2)math.floor(position);
                if (math.any(cell < 0) || math.any(cell >= GroundSize - 1)) return NoGround;
                float2 t = position - cell;
                float* height = Ground + cell.x + GroundSize.x * cell.y;
                return math.lerp(math.lerp(height[0], height[1], t.x),
                    math.lerp(height[GroundSize.x], height[GroundSize.x + 1], t.x), t.y);
            }
        }

        // Native memory of one build.
        private sealed class Memory : IDisposable
        {
            private readonly List<IntPtr> _blocks = new();

            public T* Get<T>(long count) where T : unmanaged
            {
                void* block = UnsafeUtility.Malloc(Math.Max(1, count) * sizeof(T), UnsafeUtility.AlignOf<T>(),
                    Allocator.Persistent);
                _blocks.Add((IntPtr)block);
                return (T*)block;
            }

            public T* Copy<T>(T[] source) where T : unmanaged
            {
                T* target = Get<T>(source.Length);
                fixed (T* first = source) UnsafeUtility.MemCpy(target, first, (long)source.Length * sizeof(T));
                return target;
            }

            public void Dispose()
            {
                foreach (IntPtr block in _blocks)
                {
                    UnsafeUtility.Free((void*)block, Allocator.Persistent);
                }
                _blocks.Clear();
            }
        }

        private static ParallelOptions Threads => new()
        {
            // The editor keeps the other threads.
            MaxDegreeOfParallelism = Mathf.Max(1, Environment.ProcessorCount / 2)
        };

        /// <summary>Adds the rocks of the cave parts with a lining depth. Any thread.</summary>
        /// <param name="cave">The lined parts and the parts near them.</param>
        /// <param name="bumpSize">Size of the bumps on natural walls, in meters.</param>
        /// <returns>The share of the walls and the roof that the rocks cover, from 0 to 1.</returns>
        internal static float Build(CaveSegment[] cave, float bumpSize, CaveRockLining settings,
            List<CliffWallKitPiece> pieces, TerrainHeightSampler terrain, List<CliffWallKitBuilder.Placement> result,
            CancellationToken cancel = default)
        {
            if (pieces.Count == 0) return 0f;
            using var memory = new Memory();
            var scene = new Scene
            {
                Reach = settings.Reach, Tilt = math.radians(settings.Tilt), Turn = math.radians(settings.Turn),
                RepeatDistance = math.max(0.1f, settings.RepeatDistance), BumpSize = bumpSize
            };
            var sources = new List<(GameObject Prefab, Quaternion Rotation)>();
            AddPieces(&scene, memory, pieces, sources);
            float longest = 0f;
            for (int side = 0; side < sources.Count; side++)
            {
                longest = math.max(longest, scene.Sides[side].Longest);
            }
            float rockReach = longest * math.max(math.cmax(settings.BlockScale), math.cmax(settings.FillScale));
            AddCave(&scene, memory, cave, terrain, 2f * rockReach, cancel);
            if (scene.SampleCount == 0 || cancel.IsCancellationRequested) return 0f;
            scene.Placed = memory.Get<Rock>(settings.MaximumRocks);

            Fill(&scene, settings, settings.BlockScale, true, cancel);
            Fill(&scene, settings, settings.FillScale, false, cancel);
            for (int index = 0; index < scene.PlacedCount; index++)
            {
                Rock rock = scene.Placed[index];
                (GameObject prefab, Quaternion rotation) = sources[rock.Side];
                result.Add(new CliffWallKitBuilder.Placement
                {
                    Prefab = prefab, Position = rock.Position, Rotation = (Quaternion)rock.Frame * rotation,
                    Scale = rock.Scale
                });
            }
            int covered = 0;
            for (int index = 0; index < scene.SampleCount; index++)
            {
                if (scene.Samples[index].Covered) covered++;
            }
            return covered / (float)scene.SampleCount;
        }

        #region Input
        private static void AddPieces(Scene* scene, Memory memory, List<CliffWallKitPiece> pieces,
            List<(GameObject, Quaternion)> sources)
        {
            var sides = new List<Side>();
            int2 Add(CliffWallKitPiece piece, CliffWallKitPiece.View[] views)
            {
                var range = new int2(sides.Count, views.Length);
                foreach (CliffWallKitPiece.View view in views)
                {
                    sides.Add(ReadSide(memory, view, piece.Longest));
                    sources.Add((piece.Prefab, view.Rotation));
                }
                return range;
            }

            scene->Pieces = memory.Get<Piece>(pieces.Count);
            scene->PieceCount = pieces.Count;
            for (int index = 0; index < pieces.Count; index++)
            {
                CliffWallKitPiece piece = pieces[index];
                int2 roofs = Add(piece, piece.Views);
                scene->Pieces[index] = new Piece
                {
                    Roofs = roofs, Walls = piece.Uprights.Length > 0 ? Add(piece, piece.Uprights) : roofs
                };
            }
            scene->Sides = memory.Copy(sides.ToArray());
        }

        private static Side ReadSide(Memory memory, CliffWallKitPiece.View view, float longest)
        {
            int count = view.Front.Length;
            var min = new float2(float.MaxValue);
            var max = new float2(float.MinValue);
            var depths = new float[count];
            for (int index = 0; index < count; index++)
            {
                float3 point = view.Front[index];
                min = math.min(min, point.xy);
                max = math.max(max, point.xy);
                depths[index] = point.z;
            }
            Array.Sort(depths);
            int stride = Mathf.Max(1, count / TestPoints);
            var side = new Side
            {
                Min = min, Size = (int2)math.round((max - min) / view.Cell) + 1, Cell = view.Cell, Longest = longest,
                Middle = depths[count / 2], Points = (count + stride - 1) / stride
            };
            int cells = side.Size.x * side.Size.y;
            side.FrontDepth = memory.Get<float>(cells);
            side.BackDepth = memory.Get<float>(cells);
            side.Front = memory.Get<float3>(side.Points);
            side.Back = memory.Get<float3>(side.Points);
            for (int cell = 0; cell < cells; cell++)
            {
                side.FrontDepth[cell] = float.NaN;
                side.BackDepth[cell] = 0f;
            }
            for (int index = 0; index < count; index++)
            {
                var place = (int2)math.round((((float3)view.Front[index]).xy - min) / view.Cell);
                side.FrontDepth[place.x + place.y * side.Size.x] = view.Front[index].z;
                side.BackDepth[place.x + place.y * side.Size.x] = view.Back[index].z;
                if (index % stride != 0) continue;
                side.Front[index / stride] = view.Front[index];
                side.Back[index / stride] = view.Back[index];
            }
            return side;
        }

        // Reads the cave distances and the terrain heights around the lined parts, and finds the samples.
        private static void AddCave(Scene* scene, Memory memory, CaveSegment[] cave, TerrainHeightSampler terrain,
            float margin, CancellationToken cancel)
        {
            var min = new float3(float.MaxValue);
            var max = new float3(float.MinValue);
            float lining = 0f;
            foreach (CaveSegment segment in cave)
            {
                if (segment.Lining <= 0f) continue;
                min = math.min(min, segment.BoundsMin);
                max = math.max(max, segment.BoundsMax);
                lining = math.max(lining, segment.Lining);
            }
            if (lining <= 0f) return;
            min -= margin;
            max += margin;
            scene->Segments = memory.Copy(cave);
            scene->SegmentCount = cave.Length;
            scene->Behind = 2f * lining + CaveField.LiningBetween;

            scene->GroundFirst = (int2)math.floor(min.xz / Spacing);
            scene->GroundSize = (int2)math.ceil(max.xz / Spacing) - scene->GroundFirst + 1;
            scene->Ground = memory.Get<float>((long)scene->GroundSize.x * scene->GroundSize.y);
            Parallel.For(0, scene->GroundSize.y, Threads, row =>
            {
                float* heights = scene->Ground + (long)row * scene->GroundSize.x;
                float z = (scene->GroundFirst.y + row) * Spacing;
                for (int column = 0; column < scene->GroundSize.x; column++)
                {
                    heights[column] = terrain.TrySampleHeight((scene->GroundFirst.x + column) * Spacing, z,
                        out float height) ? height : NoGround;
                }
            });

            // Only the blocks that a cave part reaches have values.
            scene->Blocks = Box.Around(min, max, BlockSize);
            scene->BlockPlaces = memory.Get<int>(scene->Blocks.Length);
            var reached = new HashSet<int>();
            foreach (CaveSegment segment in cave)
            {
                Box box = Box.Around(math.clamp(segment.BoundsMin, min, max), math.clamp(segment.BoundsMax, min, max),
                    BlockSize);
                for (int index = 0; index < box.Length; index++)
                {
                    reached.Add(scene->Blocks.Index(box.Cell(index)));
                }
            }
            var blocks = new List<int>(reached);
            blocks.Sort();
            UnsafeUtility.MemSet(scene->BlockPlaces, 0xff, scene->Blocks.Length * (long)sizeof(int));
            for (int place = 0; place < blocks.Count; place++)
            {
                scene->BlockPlaces[blocks[place]] = place;
            }
            scene->Distances = memory.Get<float>((long)blocks.Count * BlockValues);
            var found = memory.Get<UnsafeList<Sample>>(blocks.Count);
            UnsafeUtility.MemClear(found, blocks.Count * (long)sizeof(UnsafeList<Sample>));
            try
            {
                Parallel.For(0, blocks.Count, Threads, place =>
                {
                    if (!cancel.IsCancellationRequested) ReadBlock(scene, blocks[place], found + place);
                });
                if (cancel.IsCancellationRequested) return;
                int count = 0;
                for (int place = 0; place < blocks.Count; place++)
                {
                    count += found[place].Length;
                }
                scene->Samples = memory.Get<Sample>(count);
                scene->Cells = Box.Around(min, max, SearchCell);
                scene->CellStarts = memory.Get<int>(scene->Cells.Length + 1);
                SortSamples(scene, found, blocks.Count);
            }
            finally
            {
                for (int place = 0; place < blocks.Count; place++)
                {
                    found[place].Dispose();
                }
            }
        }

        // Puts the samples of all blocks in the order of their search cells. Two points can move to the same place of the
        // outline, and only the first one stays.
        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        private static void SortSamples(Scene* scene, UnsafeList<Sample>* found, int blocks)
        {
            int cells = scene->Cells.Length;
            int* next = scene->CellStarts;
            UnsafeUtility.MemClear(next, (cells + 1L) * sizeof(int));
            var known = new UnsafeHashSet<int3>(1024, Allocator.Persistent);
            for (int block = 0; block < blocks; block++)
            {
                int kept = 0;
                for (int index = 0; index < found[block].Length; index++)
                {
                    Sample sample = found[block][index];
                    if (!known.Add((int3)math.round(sample.Position / Spacing))) continue;
                    found[block][kept++] = sample;
                    next[SearchCellOf(*scene, sample) + 1]++;
                }
                found[block].Length = kept;
                scene->SampleCount += kept;
            }
            known.Dispose();
            for (int cell = 0; cell < cells; cell++)
            {
                next[cell + 1] += next[cell];
            }
            for (int block = 0; block < blocks; block++)
            {
                for (int index = 0; index < found[block].Length; index++)
                {
                    Sample sample = found[block][index];
                    scene->Samples[next[SearchCellOf(*scene, sample)]++] = sample;
                }
            }
            // Each start is now the start of the next cell.
            for (int cell = cells; cell > 0; cell--)
            {
                next[cell] = next[cell - 1];
            }
            next[0] = 0;
        }

        private static int SearchCellOf(in Scene scene, in Sample sample)
        {
            return scene.Cells.Index((int3)math.floor(sample.Position / SearchCell));
        }

        // Writes the distances of a block, and adds the samples of its points.
        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        private static void ReadBlock(Scene* scene, int block, UnsafeList<Sample>* samples)
        {
            float3 low = (float3)scene->Blocks.Cell(block) * BlockSize;
            // The parts that the samples of the block read.
            float reach = scene->Behind + 2f * Spacing;
            *samples = new UnsafeList<Sample>(64, Allocator.Persistent);
            var near = new UnsafeList<CaveSegment>(16, Allocator.Persistent);
            for (int index = 0; index < scene->SegmentCount; index++)
            {
                CaveSegment segment = scene->Segments[index];
                if (math.all(segment.BoundsMax >= low - reach) && math.all(segment.BoundsMin <= low + BlockSize + reach))
                {
                    near.Add(segment);
                }
            }
            NativeArray<CaveSegment> cave = NativeArrayUnsafeUtility.ConvertExistingDataToNativeArray<CaveSegment>(near.Ptr,
                near.Length, Allocator.None);
            float* values = scene->Distances + (long)scene->BlockPlaces[block] * BlockValues;
            for (int index = 0; index < BlockValues; index++)
            {
                var cell = new int3(index % BlockPoints, index / BlockPoints % BlockPoints,
                    index / (BlockPoints * BlockPoints));
                float3 point = low + (float3)cell * Spacing;
                float distance = CaveField.Evaluate(cave, point, scene->BumpSize, 0f, 1f);
                values[index] = math.min(Far, distance);
                if (math.any(cell == BlockCells) || math.abs(distance) > Spacing) continue;
                if (TrySample(*scene, cave, point, out Sample sample)) samples->Add(sample);
            }
            near.Dispose();
        }

        // Moves a point to the nearest place of the cave outline. False on a floor, on a part without a lining and close to
        // the terrain surface.
        private static bool TrySample(in Scene scene, NativeArray<CaveSegment> cave, float3 point, out Sample sample)
        {
            sample = default;
            float3 air = float3.zero;
            for (int step = 0; step < 3; step++)
            {
                air = AirDirection(scene, cave, point);
                if (math.all(air == 0f)) return false;
                point += air * Distance(scene, cave, point);
            }
            if (math.abs(Distance(scene, cave, point)) > 0.1f || air.y > FloorFacing) return false;
            float nearest = float.MaxValue;
            float lining = 0f;
            for (int index = 0; index < cave.Length; index++)
            {
                float distance = CaveField.Segment(cave[index], point, out _);
                if (distance >= nearest) continue;
                nearest = distance;
                lining = cave[index].Lining;
            }
            if (lining <= 0f) return false;
            // The generated wall does not move back there.
            if (scene.GroundHeight(point.xz) - point.y < lining + 1.5f) return false;
            lining = math.min(lining, SpaceBehind(scene, cave, point, air, lining));
            if (lining < LeastSpace) return false;
            sample = new Sample { Position = point, Air = air, Lining = lining };
            return true;
        }

        // Space for the rocks behind the outline. It is less where another cave part lies close behind the wall, because
        // the generated rock stays between the two.
        private static float SpaceBehind(in Scene scene, NativeArray<CaveSegment> cave, float3 point, float3 air,
            float lining)
        {
            const float step = 0.25f;
            for (float behind = step; behind <= 2f * lining + CaveField.LiningBetween; behind += step)
            {
                float distance = Distance(scene, cave, point - air * behind);
                if (distance < behind * 0.6f - 0.1f) return (behind + distance - CaveField.LiningBetween) * 0.5f;
            }
            return lining;
        }

        private static float3 AirDirection(in Scene scene, NativeArray<CaveSegment> cave, float3 point)
        {
            const float step = 0.15f;
            var x = new float3(step, 0f, 0f);
            var gradient = new float3(
                Distance(scene, cave, point + x) - Distance(scene, cave, point - x),
                Distance(scene, cave, point + x.yxz) - Distance(scene, cave, point - x.yxz),
                Distance(scene, cave, point + x.yzx) - Distance(scene, cave, point - x.yzx));
            return -math.normalizesafe(gradient);
        }

        private static float Distance(in Scene scene, NativeArray<CaveSegment> cave, float3 point)
        {
            return CaveField.Evaluate(cave, point, scene.BumpSize, 0f, 1f);
        }
        #endregion

        #region Rocks
        // Visits the open samples in a fixed random order, and puts the best of many tested rocks at each.
        private static void Fill(Scene* scene, CaveRockLining settings, Vector2 scales, bool large, CancellationToken cancel)
        {
            int count = scene->SampleCount;
            var order = new int[count];
            var keys = new uint[count];
            for (int index = 0; index < count; index++)
            {
                order[index] = index;
                // The order depends on the place, so a change of one part keeps the rocks of the others.
                keys[index] = Hash(settings.Seed, scene->Samples[index].Position, large ? 1 : 2);
                scene->Samples[index].Failed = false;
            }
            Array.Sort(keys, order);
            scene->Scales = scales;
            scene->Large = large;
            const int batches = Attempts / AttemptBatch;
            var tests = new Rock[batches];
            int start = 0;
            uint seed = 0;
            ParallelOptions options = Threads;
            Action<int> test = batch =>
            {
                Rock rock;
                Test(scene, start, seed, batch * AttemptBatch, &rock);
                tests[batch] = rock;
            };
            foreach (int sample in order)
            {
                if (cancel.IsCancellationRequested || scene->PlacedCount >= settings.MaximumRocks) return;
                if (scene->Samples[sample].Covered || scene->Samples[sample].Failed) continue;
                start = sample;
                seed = Hash(settings.Seed, scene->Samples[sample].Position, large ? 3 : 4);
                Parallel.For(0, batches, options, test);
                Rock best = tests[0];
                foreach (Rock rock in tests)
                {
                    if (rock.Score > best.Score) best = rock;
                }
                if (best.Score > float.MinValue)
                {
                    Place(scene, &best);
                }
                else
                {
                    Fail(scene, sample);
                }
            }
        }

        // The best rock of a batch of attempts at a sample. Its score is MinValue when no rock fits.
        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        private static void Test(Scene* scene, int sample, uint seed, int first, Rock* best)
        {
            *best = new Rock { Score = float.MinValue };
            for (int attempt = first; attempt < first + AttemptBatch; attempt++)
            {
                Random random = Random.CreateFromIndex(seed + (uint)attempt * 7919u);
                if (TryRock(*scene, scene->Samples[sample], ref random, out Rock rock) && rock.Score > best->Score)
                {
                    *best = rock;
                }
            }
        }

        // Adds a rock and marks the samples that it covers.
        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        private static void Place(Scene* scene, Rock* rock)
        {
            Cover(*scene, *rock, true, out _, out _, out _);
            scene->Placed[scene->PlacedCount++] = *rock;
        }

        // Closes the samples around a place where no rock fits.
        [BurstCompile(CompileSynchronously = true, DisableSafetyChecks = true)]
        private static void Fail(Scene* scene, int sample)
        {
            float3 position = scene->Samples[sample].Position;
            CellRange(*scene, position, FailedReach, out int3 low, out int3 high);
            for (int z = low.z; z <= high.z; z++)
            {
                for (int y = low.y; y <= high.y; y++)
                {
                    int cell = scene->Cells.Index(new int3(low.x, y, z));
                    int end = scene->CellStarts[cell + high.x - low.x + 1];
                    for (int index = scene->CellStarts[cell]; index < end; index++)
                    {
                        scene->Samples[index].Failed |=
                            math.distancesq(scene->Samples[index].Position, position) < FailedReach * FailedReach;
                    }
                }
            }
        }

        // One rock with a random side, size and turn near the sample. False when it does not fit or adds too little.
        private static bool TryRock(in Scene scene, in Sample sample, ref Random random, out Rock rock)
        {
            Piece piece = scene.Pieces[random.NextInt(scene.PieceCount)];
            bool wall = math.abs(sample.Air.y) < WallFacing;
            int2 sides = wall ? piece.Walls : piece.Roofs;
            rock = new Rock { Side = sides.x + random.NextInt(sides.y) };
            ref Side side = ref scene.Sides[rock.Side];
            float scale = math.lerp(scene.Scales.x, scene.Scales.y, random.NextFloat());
            float3 up = wall ? math.up() : math.rotate(quaternion.RotateY(random.NextFloat(2f * math.PI)), math.forward());
            float roll = random.NextFloat(-1f, 1f) * scene.Tilt + (random.NextBool() ? math.PI : 0f);
            var turn = new float3(random.NextFloat(-1f, 1f) * scene.Tilt, random.NextFloat(-1f, 1f) * scene.Turn, roll);
            quaternion frame = math.mul(quaternion.LookRotationSafe(sample.Air, up), quaternion.EulerZXY(turn));
            // The sample lies anywhere in the middle part of the front.
            float2 size = (float2)side.Size * side.Cell;
            float2 target = side.Min + size * (0.5f + 0.32f * random.NextFloat2(-1f, 1f));
            float3 forward = math.rotate(frame, math.forward());
            float3 position = sample.Position - math.rotate(frame, new float3(target, side.Middle)) * scale;

            float3* front = stackalloc float3[2 * TestPoints];
            for (int point = 0; point < side.Points; point++)
            {
                front[point] = math.rotate(frame, side.Front[point]) * scale;
            }
            // The farthest points into the cave, the farthest first. The last of them can touch the limit.
            int past = side.Points - (int)((side.Points - 1) * (1f - PastShare));
            float* farthest = stackalloc float[past];
            float limit = scene.Reach;
            bool fits = false;
            for (int step = 0; step < DepthSteps && !fits; step++)
            {
                for (int place = 0; place < past; place++)
                {
                    farthest[place] = float.MinValue;
                }
                for (int point = 0; point < side.Points; point++)
                {
                    float reach = -scene.Distance(position + front[point]);
                    if (reach <= farthest[past - 1]) continue;
                    int place = past - 1;
                    for (; place > 0 && farthest[place - 1] < reach; place--)
                    {
                        farthest[place] = farthest[place - 1];
                    }
                    farthest[place] = reach;
                }
                float move = math.max(farthest[past - 1] - limit, farthest[0] - limit - PastReach);
                fits = math.abs(move) < 0.05f;
                position -= forward * move;
            }
            // The rock must leave all other passages, floors and the terrain surface free too.
            for (int point = 0; point < side.Points; point++)
            {
                float3 frontPoint = position + front[point];
                float3 backPoint = position + math.rotate(frame, side.Back[point]) * scale;
                int steps = math.max(1, (int)math.ceil(math.distance(frontPoint, backPoint) / 1.5f));
                for (int step = 0; step <= steps; step++)
                {
                    float3 inside = math.lerp(frontPoint, backPoint, step / (float)steps);
                    if (-scene.Distance(inside) > limit + PastReach + 0.05f ||
                        scene.GroundHeight(inside.xz) - inside.y < GroundCover) return false;
                }
            }

            rock.Position = position;
            rock.Frame = frame;
            rock.Scale = scale;
            Cover(scene, rock, false, out float fresh, out float repeat, out float recess);
            float mean = side.Longest * scale;
            if (fresh < (scene.Large ? mean * mean * LargeGain : SmallGain)) return false;
            float same = 0f;
            for (int index = 0; index < scene.PlacedCount; index++)
            {
                if (scene.Placed[index].Side != rock.Side) continue;
                same = math.max(same, 1f - math.distance(scene.Placed[index].Position, position) / scene.RepeatDistance);
            }
            rock.Score = fresh - OverlapCost * repeat - RecessCost * recess - RepeatCost * fresh * same;
            return true;
        }

        // Finds the samples behind the front of a rock. Recess is the area times the share of the lining depth in front of
        // the rock.
        private static void Cover(in Scene scene, in Rock rock, bool mark, out float fresh, out float repeat,
            out float recess)
        {
            fresh = 0f;
            repeat = 0f;
            recess = 0f;
            const float area = Spacing * Spacing;
            ref Side side = ref scene.Sides[rock.Side];
            quaternion toRock = math.conjugate(rock.Frame);
            float3 forward = math.rotate(rock.Frame, math.forward());
            CellRange(scene, rock.Position, side.Longest * rock.Scale, out int3 low, out int3 high);
            if (low.x > high.x) return;
            for (int z = low.z; z <= high.z; z++)
            {
                for (int y = low.y; y <= high.y; y++)
                {
                    int cell = scene.Cells.Index(new int3(low.x, y, z));
                    int end = scene.CellStarts[cell + high.x - low.x + 1];
                    for (int index = scene.CellStarts[cell]; index < end; index++)
                    {
                        ref Sample sample = ref scene.Samples[index];
                        if (math.dot(sample.Air, forward) < 0.35f || !IsBehind(side, rock.Scale,
                                math.rotate(toRock, sample.Position - rock.Position), sample.Lining, out float depth))
                        {
                            continue;
                        }
                        if (sample.Covered)
                        {
                            repeat += area;
                            continue;
                        }
                        fresh += area;
                        recess += area * math.saturate(depth / sample.Lining);
                        if (mark) sample.Covered = true;
                    }
                }
            }
        }

        // The search cells around a place. Empty when it is far from all samples.
        private static void CellRange(in Scene scene, float3 position, float reach, out int3 low, out int3 high)
        {
            low = math.max((int3)math.floor((position - reach) / SearchCell), scene.Cells.First);
            high = math.min((int3)math.floor((position + reach) / SearchCell), scene.Cells.First + scene.Cells.Count - 1);
        }

        // True when the rock closes the view at a sample and a little around it. The depth is the distance of the front
        // behind the outline.
        private static bool IsBehind(in Side side, float scale, float3 local, float lining, out float depth)
        {
            depth = 0f;
            for (int corner = 0; corner < 5; corner++)
            {
                float2 point = local.xy;
                if (corner > 0) point[(corner - 1) / 2] += (corner & 1) == 1 ? CoverMargin : -CoverMargin;
                var cell = (int2)math.round((point / scale - side.Min) / side.Cell);
                if (math.any(cell < 0) || math.any(cell >= side.Size)) return false;
                int index = cell.x + cell.y * side.Size.x;
                float front = side.FrontDepth[index] * scale;
                float back = side.BackDepth[index] * scale;
                if (math.isnan(front)) return false;
                float behind = local.z - front;
                if (behind > lining - WallSpace || front - back < LeastDepth) return false;
                // The rock lies in front of the outline here, for example at a corner of the cave.
                if (local.z < back) return false;
                if (corner == 0) depth = math.max(0f, behind);
            }
            return true;
        }

        private static uint Hash(int seed, float3 position, int salt)
        {
            var cell = (int3)math.round(position / Spacing);
            return math.hash(new uint4((uint3)cell, (uint)(seed * 31 + salt)));
        }
        #endregion
    }
}
