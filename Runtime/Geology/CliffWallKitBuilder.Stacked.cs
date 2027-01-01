using System.Collections.Generic;
using System.Threading;
using LoogaSoft.NativeMemory;
using UnityEngine;

namespace LoogaSoft.Terrain.Geology
{
    // The stacked layout. Upright blocks stand in stacks from the rim down into the ground. The stacks overlap along the
    // wall. The back of each block is in the terrain, so the blocks must be solid and deep. Small blocks close the gaps.
    // The wall has sections. The random values of a section and of a gap depend only on their own place, so an edit of the
    // spline or the terrain changes the blocks near it and keeps the rest of the wall.
    internal static partial class CliffWallKitBuilder
    {
        // Blocks tested for each place.
        private const int BlockAttempts = 14;
        // Largest number of blocks in one stack.
        private const int StackLimit = 24;
        // Share of the front of a block that can be behind the terrain face.
        private const float BuriedShare = 0.06f;
        // Share of a block that can be past the end of the face.
        private const float StackOutsideShare = 0.35f;
        // Share of the points of a block that can be over the height limit of an opening.
        private const float BlockedShare = 0.004f;
        // Step back of a block that stands in an opening, in meters, and the number of steps.
        private const float OpeningStep = 0.5f;
        private const int OpeningSteps = 14;
        // Distance of the points in a block that the cave test reads, in meters.
        private const float CaveTestStep = 2f;
        // Distance of the front of a block past the proud limit, in meters, where the terrain face is uneven.
        private const float UnevenReach = 2f;
        // Score of a square meter of block that shows the same side again nearby.
        private const float RepeatCost = 0.8f;
        // Least new area of a block that closes a gap, in square meters at scale 1.
        private const float SmallestFill = 1f;
        // The gap fill tests one cell of each square with this many cells on a side, and then the cells between.
        private const int FillStride = 4;
        // Mean width of a block at scale 1 as a share of its longest horizontal side. It gives the distance of the stacks.
        private const float BlockWidthShare = 1.05f;
        // Overlap of the stacks and rows on a tall face. The edges of large blocks lie far behind their front.
        private const float TallStackOverlap = 0.36f;
        private const float TallRowOverlap = 0.2f;
        // A block that comes out of the ground behind the rim goes down by this much at most, in meters. The ground counts from
        // the reach behind the rim. The blocks stay the cover below it, because their detailed mesh is rougher than the
        // tested points. The slack is the height that can stay.
        private const float LargestLowering = 2.5f;
        private const float RimGroundReach = 0.75f;
        private const float RimGroundCover = 0.3f;
        private const float RimGroundSlack = 0.1f;
        private const int RimGroundSteps = 6;
        // Steps of the search for the column at a point.
        private const int ColumnSearchSteps = 12;

        private static void FillStacked(FaceMap map, Column[] columns, CliffWallKit kit, List<CliffWallKitPiece> pieces,
            KitClearance clearance, List<Placement> result, CancellationToken cancel)
        {
            List<CliffWallKitPiece> blocks = pieces.FindAll(piece => piece.Uprights.Length > 0);
            if (blocks.Count == 0) return;

            var placed = new List<Candidate>();
            float width = 0f;
            foreach (CliffWallKitPiece piece in blocks)
            {
                width += Mathf.Max(piece.Max.x - piece.Min.x, piece.Max.z - piece.Min.z) * BlockWidthShare / blocks.Count;
            }
            int start = 0;
            while (start < columns.Length && placed.Count < kit.MaximumPieces && !cancel.IsCancellationRequested)
            {
                int end = start + 1;
                while (end < columns.Length && columns[end].Section == columns[start].Section) end++;
                AddSection(map, columns, kit, blocks, clearance, start, end, width, placed);
                start = end;
            }
            CloseGaps(map, columns, kit, blocks, clearance, FillStride, 0, placed, cancel);
            CloseGaps(map, columns, kit, blocks, clearance, FillStride, FillStride / 2, placed, cancel);
            foreach (Candidate candidate in placed)
            {
                AddPlacement(candidate, result);
            }
        }

        // Adds the stacks of a section at even distances along the foot of the face. On a convex corner the foot is longer
        // than the spline.
        private static void AddSection(FaceMap map, Column[] columns, CliffWallKit kit, List<CliffWallKitPiece> blocks,
            KitClearance clearance, int start, int end, float width, List<Candidate> placed)
        {
            var lengths = new float[end - start];
            float scale = 0f;
            float tallShare = 0f;
            for (int index = start + 1; index < end; index++)
            {
                float step = Vector3.Distance(FootPoint(map, columns, index - 1), FootPoint(map, columns, index));
                // A jump of the foot between two faces is not a length along the wall.
                lengths[index - start] = lengths[index - start - 1] + Mathf.Clamp(step, ColumnSpacing, ColumnSpacing * 8f);
                scale = Mathf.Max(scale, TallFactor(columns[index], kit));
                tallShare = Mathf.Max(tallShare, TallShare(columns[index], kit));
            }
            float length = lengths[end - start - 1];
            float spacing = width * Mathf.Max(1f, scale) * (kit.BlockScale.x + kit.BlockScale.y) * 0.5f *
                            (1f - Mathf.Lerp(kit.StackOverlap, TallStackOverlap, tallShare));
            int count = Mathf.Max(1, Mathf.RoundToInt(length / Mathf.Max(1f, spacing)));
            int first = placed.Count;
            for (int stack = 0; stack < count; stack++)
            {
                var random = new System.Random(Hash(kit.Seed, columns[start].Section, stack));
                float along = length * (stack + 0.5f + Range(random, new Vector2(-0.2f, 0.2f))) / count;
                int index = System.Array.BinarySearch(lengths, along);
                index = start + Mathf.Clamp(index < 0 ? ~index : index, 0, end - start - 1);
                if (!columns[index].Active) continue;
                AddStack(map, columns, kit, blocks, clearance, index, random, first, placed);
            }
        }

        // Scale factor of the blocks at a column. Tall faces have larger blocks.
        private static float TallFactor(in Column column, CliffWallKit kit)
        {
            if (!column.Active) return 1f;
            float height = column.RimHeight - column.FootHeight;
            return Mathf.Lerp(1f, kit.TallScale, Mathf.InverseLerp(kit.TallHeights.x, kit.TallHeights.y, height));
        }

        // From 0 on a low face to 1 on a tall face.
        private static float TallShare(in Column column, CliffWallKit kit)
        {
            return column.Active
                ? Mathf.InverseLerp(kit.TallHeights.x, kit.TallHeights.y, column.RimHeight - column.FootHeight)
                : 0f;
        }

        // Distance of the block front in front of the face. On a tall face it follows a slow pattern of the world position,
        // so the buttresses stay in place when the spline changes. The buttresses stand out more near their foot.
        private static float Proud(in Column column, float height, CliffWallKit kit, System.Random random)
        {
            float low = Range(random, kit.ProudRange);
            float share = TallShare(column, kit);
            if (share <= 0f) return low;

            float x = column.Origin.x + kit.Seed * 17.3f;
            float z = column.Origin.z - kit.Seed * 11.9f;
            float form = Mathf.PerlinNoise(x / kit.TallReliefLength, z / kit.TallReliefLength);
            float detail = Mathf.PerlinNoise(x * 3.1f / kit.TallReliefLength + height * 0.02f, z * 3.1f / kit.TallReliefLength);
            float relief = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(0.3f, 0.7f, form * 0.7f + detail * 0.3f));
            float depth = Mathf.InverseLerp(column.RimHeight, column.FootHeight, height);
            float tall = Mathf.Lerp(kit.TallProudRange.x, kit.TallProudRange.y, relief * Mathf.Lerp(0.45f, 1f, depth)) +
                         Range(random, kit.LedgeStep);
            return Mathf.Lerp(low, Mathf.Clamp(tall, kit.TallProudRange.x, kit.TallProudRange.y), share);
        }

        private static float ProudLimit(in Column column, CliffWallKit kit)
        {
            return Mathf.Lerp(kit.ProudRange.y, kit.TallProudRange.y, TallShare(column, kit));
        }

        private static int Hash(int a, int b, int c)
        {
            unchecked
            {
                uint hash = 2166136261u;
                hash = (hash ^ (uint)a) * 16777619u;
                hash = (hash ^ (uint)b) * 16777619u;
                hash = (hash ^ (uint)c) * 16777619u;
                hash ^= hash >> 15;
                hash *= 2246822519u;
                hash ^= hash >> 13;
                return (int)(hash & 0x7fffffff);
            }
        }

        private static Vector3 FootPoint(FaceMap map, Column[] columns, int index)
        {
            Column column = columns[index];
            if (!column.Active) return column.Origin;
            float face = map.Face[index + map.Row(column.FootHeight) * map.Columns];
            return column.Origin + column.Outward * (float.IsNaN(face) ? 0f : face);
        }

        // Adds blocks from the rim down to the foot. The block at the first index is the first one of the section.
        private static void AddStack(FaceMap map, Column[] columns, CliffWallKit kit, List<CliffWallKitPiece> blocks,
            KitClearance clearance, int index, System.Random random, int first, List<Candidate> placed)
        {
            Column column = columns[index];
            float top = column.RimHeight + Range(random, kit.RimRise);
            float tall = TallFactor(column, kit);
            float share = TallShare(column, kit);
            float proud = Proud(column, top, kit, random);
            for (int count = 0; top > column.FootHeight && count < StackLimit; count++)
            {
                var best = new Candidate { Score = float.MinValue };
                for (int attempt = 0; attempt < BlockAttempts; attempt++)
                {
                    CliffWallKitPiece piece = blocks[random.Next(blocks.Count)];
                    float scale = Range(random, kit.BlockScale) * tall *
                                  Mathf.Lerp(1f, Range(random, kit.TallVariation), share);
                    // On a tall face each block moves along the wall, so the stacks do not read as columns.
                    float shift = Range(random, new Vector2(-0.3f, 0.3f)) * share * scale * (piece.Max.x - piece.Min.x);
                    int place = map.Column(index + Mathf.RoundToInt(shift / ColumnSpacing));
                    if (place < 0 || !columns[place].Active) place = index;
                    Candidate candidate = TestBlock(map, columns, kit, piece, scale, place, top, proud, clearance, random, first,
                        placed);
                    if (candidate.Score > best.Score)
                    {
                        best = candidate;
                    }
                }
                if (best.Piece == null) break;

                MarkBlock(map, columns, best);
                placed.Add(best);
                top -= best.Height * (1f - Mathf.Lerp(kit.RowOverlap, TallRowOverlap, share) * Range(random, new Vector2(0.6f, 1.4f)));
                proud = share > 0f
                    ? Proud(column, top, kit, random)
                    : Mathf.Clamp(proud + Range(random, kit.LedgeStep), kit.ProudRange.x, kit.ProudRange.y);
            }
        }

        // Closes the open cells of the map with small blocks that stand further back than the stacks. The offset gives the
        // tested cell of each square.
        private static void CloseGaps(FaceMap map, Column[] columns, CliffWallKit kit, List<CliffWallKitPiece> blocks,
            KitClearance clearance, int stride, int offset, List<Candidate> placed,
            CancellationToken cancel)
        {
            int baseRow = Mathf.RoundToInt(map.Bottom / CellSize);
            using var failed = new LoogaArray<bool>("Kit wall failed cells");
            failed.Resize(map.Needed.Length);
            int sectionStart = 0;
            for (int index = 0; index < map.Columns; index++)
            {
                if (columns[index].Section != columns[sectionStart].Section)
                {
                    sectionStart = index;
                }
                if ((index - sectionStart) % stride != offset || !columns[index].Active) continue;
                float tall = TallFactor(columns[index], kit);
                float smallest = SmallestFill * Mathf.Pow(tall, 1.6f);
                int reach = Mathf.CeilToInt(Mathf.Sqrt(smallest) / CellSize);
                for (int row = 0; row < map.Rows; row++)
                {
                    int cell = index + row * map.Columns;
                    int level = baseRow + row;
                    if (((level % stride) + stride) % stride != offset || !map.Needed[cell] || map.Covered[cell]) continue;
                    if (placed.Count >= kit.MaximumPieces || cancel.IsCancellationRequested) return;
                    if (failed[cell] || OpenArea(map, index, row, reach) < smallest) continue;

                    var random = new System.Random(Hash(kit.Seed, columns[index].Section * 4099 + index - sectionStart, level));
                    float height = map.Bottom + (row + 0.5f) * CellSize;
                    var best = new Candidate { Score = float.MinValue };
                    for (int attempt = 0; attempt < BlockAttempts; attempt++)
                    {
                        CliffWallKitPiece piece = blocks[random.Next(blocks.Count)];
                        float scale = Range(random, kit.FillScale) * tall;
                        float top = height + Range(random, new Vector2(0.3f, 0.7f)) * (piece.Max.y - piece.Min.y) * scale;
                        top = Mathf.Min(top, columns[index].RimHeight + kit.RimRise.x);
                        Candidate candidate = TestBlock(map, columns, kit, piece, scale, index, top,
                            kit.ProudRange.x * Range(random, new Vector2(0.4f, 1f)), clearance, random, placed.Count, placed);
                        if (candidate.NewArea >= smallest && candidate.Score > best.Score)
                        {
                            best = candidate;
                        }
                    }
                    if (best.Piece == null)
                    {
                        MarkFailed(map, failed, index, row, reach);
                        continue;
                    }
                    MarkBlock(map, columns, best);
                    placed.Add(best);
                }
            }
        }

        // Area of the open cells near a cell, in square meters. A block can close about this area.
        private static float OpenArea(FaceMap map, int index, int row, int reach)
        {
            int open = 0;
            for (int rowStep = -reach; rowStep <= reach; rowStep++)
            {
                int nearRow = row + rowStep;
                if (nearRow < 0 || nearRow >= map.Rows) continue;
                for (int step = -reach; step <= reach; step++)
                {
                    int near = map.Column(index + step);
                    if (near < 0) continue;
                    int cell = near + nearRow * map.Columns;
                    if (map.Needed[cell] && !map.Covered[cell]) open++;
                }
            }
            return open * ColumnSpacing * CellSize;
        }

        // No block fits near a cell, so the cells around it are not tested.
        private static void MarkFailed(FaceMap map, LoogaArray<bool> failed, int index, int row, int reach)
        {
            for (int rowStep = -reach; rowStep <= reach; rowStep++)
            {
                int nearRow = row + rowStep;
                if (nearRow < 0 || nearRow >= map.Rows) continue;
                for (int step = -reach; step <= reach; step++)
                {
                    int near = map.Column(index + step);
                    if (near >= 0)
                    {
                        failed[near + nearRow * map.Columns] = true;
                    }
                }
            }
        }

        // Sets a random side of an upright block at the column with its top at the height. The middle of its front stands
        // the proud distance in front of the face, or further where the terrain would show through.
        private static Candidate TestBlock(FaceMap map, Column[] columns, CliffWallKit kit, CliffWallKitPiece piece,
            float scale, int index, float top, float proud, KitClearance clearance, System.Random random,
            int first, List<Candidate> placed)
        {
            var result = new Candidate { Score = float.MinValue };
            Column column = columns[index];
            bool flipped = random.NextDouble() < kit.FlipChance;
            // Neighbouring sections show different sides, so a side does not repeat at their border.
            int side = random.Next(piece.Uprights.Length);
            if (piece.Uprights.Length > 1 && ((side + (flipped ? 1 : 0) + column.Section + (column.Section >> 6)) & 1) != 0)
            {
                side = (side + 1) % piece.Uprights.Length;
            }
            CliffWallKitPiece.View view = piece.Uprights[side];
            float turn = Range(random, new Vector2(-1f, 1f)) * Mathf.Lerp(kit.Turn, kit.TallTurn, TallShare(column, kit));
            float pitch = column.Lean * kit.FollowFace + Range(random, new Vector2(-kit.Tilt, kit.Tilt));
            float roll = Range(random, new Vector2(-kit.Tilt, kit.Tilt)) + (flipped ? 180f : 0f);
            Vector3 outward = Quaternion.Euler(0f, turn, 0f) * MeanOutward(map, columns, piece, scale, index);
            Quaternion frame = Quaternion.LookRotation(outward) * Quaternion.Euler(-pitch, 0f, roll);

            int count = view.Front.Length;
            int stride = Mathf.Max(1, count / TestPoints);
            float low = float.MaxValue;
            float high = float.MinValue;
            float left = float.MaxValue;
            float right = float.MinValue;
            for (int point = 0; point < count; point += stride)
            {
                Vector3 frontPoint = frame * (view.Front[point] * scale);
                Vector3 backPoint = frame * (view.Back[point] * scale);
                low = Mathf.Min(low, Mathf.Min(frontPoint.y, backPoint.y));
                high = Mathf.Max(high, Mathf.Max(frontPoint.y, backPoint.y));
                float along = Vector3.Dot(frontPoint, column.Tangent);
                left = Mathf.Min(left, along);
                right = Mathf.Max(right, along);
            }
            float pivotHeight = top - high;

            // The distances are in front of the face with the pivot at the base distance, which is at the face.
            int middleRow = map.Row(Mathf.Clamp(top - (high - low) * 0.5f, column.FootHeight, column.RimHeight));
            float depth = map.Face[index + middleRow * map.Columns];
            if (float.IsNaN(depth)) return result;

            Vector3 pivot = column.Origin + column.Outward * depth;
            var fronts = new List<float>();
            var backs = new List<float>();
            int outside = 0;
            int tested = 0;
            for (int point = 0; point < count; point += stride)
            {
                tested++;
                Vector3 frontPoint = frame * (view.Front[point] * scale);
                if (!SurfaceAt(map, columns, index, pivot + frontPoint, pivotHeight + frontPoint.y, out float distance,
                        out float face, out _))
                {
                    outside++;
                    continue;
                }
                if (!float.IsNaN(face))
                {
                    fronts.Add(distance - face);
                }
                Vector3 backPoint = frame * (view.Back[point] * scale);
                if (SurfaceAt(map, columns, index, pivot + backPoint, pivotHeight + backPoint.y, out distance, out face,
                        out _) && !float.IsNaN(face))
                {
                    backs.Add(distance - face);
                }
            }
            if (outside > tested * StackOutsideShare || fronts.Count == 0 || backs.Count == 0) return result;

            fronts.Sort();
            backs.Sort();
            float move = proud - fronts[fronts.Count / 2];
            move = Mathf.Max(move, CoverMargin - fronts[Mathf.FloorToInt(fronts.Count * BuriedShare)]);
            float outermost = fronts[Mathf.FloorToInt((fronts.Count - 1) * (1f - ProudShare))];
            move = Mathf.Min(move, ProudLimit(column, kit) + UnevenReach * TallFactor(column, kit) - outermost);
            move = Mathf.Min(move, -kit.BackDepth - backs[Mathf.FloorToInt((backs.Count - 1) * (1f - ProudShare))]);
            depth += move;
            if (clearance.RimGround != null)
            {
                float above = AboveRimGround(clearance.RimGround, kit, view, frame, scale, column, depth, pivotHeight, stride);
                if (above > LargestLowering) return result;
                pivotHeight -= above;
            }
            float clear = depth;
            if (!ClearOpenings(clearance, piece, view, frame, scale, column, pivotHeight, stride, ref depth)) return result;
            if (clearance.RimGround != null && depth < clear && AboveRimGround(clearance.RimGround, kit, view, frame, scale,
                    column, depth, pivotHeight, stride) > RimGroundSlack) return result;

            pivot = column.Origin + column.Outward * depth;
            int fresh = 0;
            int repeat = 0;
            int exposed = 0;
            for (int point = 0; point < count; point += stride)
            {
                Vector3 backPoint = frame * (view.Back[point] * scale);
                if (SurfaceAt(map, columns, index, pivot + backPoint, pivotHeight + backPoint.y, out float distance,
                        out float face, out int cell) && !float.IsNaN(face) && distance > face)
                {
                    exposed++;
                }
                Vector3 frontPoint = frame * (view.Front[point] * scale);
                if (!SurfaceAt(map, columns, index, pivot + frontPoint, pivotHeight + frontPoint.y, out distance, out face,
                        out cell)) continue;
                if (float.IsNaN(face) || distance < face + CoverMargin || !map.Needed[cell]) continue;

                if (map.Covered[cell])
                {
                    repeat++;
                }
                else
                {
                    fresh++;
                }
            }
            float pointArea = view.Cell * view.Cell * scale * scale * stride;
            result.Piece = piece;
            result.View = view;
            result.Scale = scale;
            result.Frame = frame;
            result.Column = index;
            result.Depth = depth;
            result.PivotHeight = pivotHeight;
            result.Position = pivot + Vector3.up * pivotHeight;
            result.Flipped = flipped;
            result.Height = high - low;
            result.Width = right - left;
            result.NewArea = fresh * pointArea;
            result.Score = result.NewArea - (OverlapCost * repeat + BackCost * exposed) * pointArea -
                           RepeatCost * tested * pointArea * Repetition(result, kit, first, placed);
            return result;
        }

        // Marks all cells that the front of the block covers.
        private static void MarkBlock(FaceMap map, Column[] columns, in Candidate block)
        {
            float spacing = block.View.Cell * block.Scale;
            // Surface points finer than the map need no spread. A larger spread would count gaps as covered.
            int reach = spacing > CellSize ? Mathf.CeilToInt((spacing - CellSize) * 0.5f / CellSize) : 0;
            for (int point = 0; point < block.View.Front.Length; point++)
            {
                Vector3 world = block.Position + block.Frame * (block.View.Front[point] * block.Scale);
                if (!SurfaceAt(map, columns, block.Column, world, world.y, out float distance, out _, out int cell)) continue;
                int row = cell / map.Columns;
                int columnIndex = cell % map.Columns;
                for (int rowStep = -reach; rowStep <= reach; rowStep++)
                {
                    int nearRow = row + rowStep;
                    if (nearRow < 0 || nearRow >= map.Rows) continue;
                    for (int step = -reach; step <= reach; step++)
                    {
                        int nearColumn = map.Column(columnIndex + step);
                        if (nearColumn < 0) continue;
                        int near = nearColumn + nearRow * map.Columns;
                        if (!map.Needed[near] || map.Covered[near]) continue;
                        if (distance < map.Face[near] + CoverMargin) continue;
                        map.Covered[near] = true;
                        map.CoveredCount++;
                    }
                }
            }
        }

        // Reads the map at a world point. The column is the one whose line across the face passes the point, so a point in
        // front of a corner reads the correct column. False when the point is past the end of the face.
        private static bool SurfaceAt(FaceMap map, Column[] columns, int pivotColumn, Vector3 world, float height,
            out float distance, out float face, out int cell)
        {
            distance = 0f;
            face = 0f;
            cell = 0;
            int index = pivotColumn;
            int best = -1;
            float bestAlong = float.MaxValue;
            for (int step = 0; step < ColumnSearchSteps; step++)
            {
                Column near = columns[index];
                float along = Vector3.Dot(world - near.Origin, near.Tangent);
                if (Mathf.Abs(along) < bestAlong)
                {
                    bestAlong = Mathf.Abs(along);
                    best = index;
                }
                // Half steps converge also where the lines of the columns spread.
                int move = Mathf.RoundToInt(along * 0.5f / ColumnSpacing);
                if (move == 0)
                {
                    if (Mathf.Abs(along) <= ColumnSpacing * 0.6f) break;
                    move = along > 0f ? 1 : -1;
                }
                index = map.Column(index + move);
                if (index < 0) break;
            }
            if (bestAlong > ColumnSpacing * 2f || !columns[best].Active) return false;
            Column column = columns[best];
            distance = Vector3.Dot(world - column.Origin, column.Outward);
            cell = best + map.Row(height) * map.Columns;
            // Below the foot the point is in the ground, so nothing limits it.
            face = height < column.FootHeight ? float.NaN : map.Face[cell];
            return true;
        }

        // The mean outward direction over the width of a piece. The spline turns under wide pieces.
        private static Vector3 MeanOutward(FaceMap map, Column[] columns, CliffWallKitPiece piece, float scale, int index)
        {
            float width = Mathf.Min(piece.Max.x - piece.Min.x, piece.Max.z - piece.Min.z) * scale;
            int reach = Mathf.RoundToInt(width * 0.4f / ColumnSpacing);
            Vector3 sum = Vector3.zero;
            for (int step = -reach; step <= reach; step += 4)
            {
                int near = map.Column(index + step);
                if (near >= 0 && columns[near].Active)
                {
                    sum += columns[near].Outward;
                }
            }
            return sum.sqrMagnitude > 1e-4f ? sum.normalized : columns[index].Outward;
        }

        // Largest height of a block over the level ground behind the rim, in meters. 0 = the block stays in the ground there.
        private static float AboveRimGround(TerrainHeightSampler ground, CliffWallKit kit, CliffWallKitPiece.View view,
            Quaternion frame, float scale, Column column, float depth, float pivotHeight, int stride)
        {
            Vector3 position = column.Origin + column.Outward * depth + Vector3.up * pivotHeight;
            Vector3 edge = column.Outward * RimGroundReach;
            // Ground that falls more than this toward the face is the brow. The wall covers the brow.
            float brow = RimGroundReach * Mathf.Tan(kit.ShoulderAngle * Mathf.Deg2Rad);
            // Ground below the middle of the face is in front of the wall.
            float lowest = (column.RimHeight + column.FootHeight) * 0.5f;
            float above = 0f;
            for (int point = 0; point < view.Front.Length; point += stride)
            {
                Vector3 front = position + frame * (view.Front[point] * scale);
                Vector3 back = position + frame * (view.Back[point] * scale);
                if (Mathf.Max(front.y, back.y) < lowest) continue;
                for (int step = 0; step <= RimGroundSteps; step++)
                {
                    Vector3 inside = Vector3.Lerp(front, back, step / (float)RimGroundSteps);
                    if (!ground.TrySampleHeight(inside.x, inside.z, out float height) || height < lowest ||
                        inside.y - height + RimGroundCover <= above ||
                        !ground.TrySampleHeight(inside.x + edge.x, inside.z + edge.z, out float outer) ||
                        height - outer > brow) continue;
                    above = inside.y - height + RimGroundCover;
                }
            }
            return above;
        }

        // Moves a block back until it is under the height limit of all openings and out of the caves. False when it cannot
        // clear them.
        private static bool ClearOpenings(KitClearance clearance, CliffWallKitPiece piece, CliffWallKitPiece.View view,
            Quaternion frame, float scale, Column column, float pivotHeight, int stride, ref float depth)
        {
            Vector3 center = column.Origin + column.Outward * depth + Vector3.up * pivotHeight;
            bool caves = clearance.HasCaveNear(center, piece.Longest * scale + OpeningSteps * OpeningStep);
            if (!caves && (clearance.Openings == null || clearance.Openings.Count == 0)) return true;
            for (int step = 0; step <= OpeningSteps; step++)
            {
                Vector3 position = column.Origin + column.Outward * depth + Vector3.up * pivotHeight;
                int blocked = 0;
                int tested = 0;
                for (int point = 0; point < view.Front.Length; point += stride)
                {
                    Vector3 front = position + frame * (view.Front[point] * scale);
                    Vector3 back = position + frame * (view.Back[point] * scale);
                    Vector3 middle = (front + back) * 0.5f;
                    tested++;
                    if (front.y > HeightLimit(clearance.Openings, front.x, front.z) ||
                        middle.y > HeightLimit(clearance.Openings, middle.x, middle.z) ||
                        back.y > HeightLimit(clearance.Openings, back.x, back.z) ||
                        caves && CrossesCave(clearance, front, back))
                    {
                        blocked++;
                    }
                }
                if (blocked <= tested * BlockedShare) return true;
                depth -= OpeningStep;
            }
            return false;
        }

        // Tests the depth of a block at steps shorter than the narrowest passage.
        private static bool CrossesCave(KitClearance clearance, Vector3 front, Vector3 back)
        {
            int steps = Mathf.CeilToInt(Vector3.Distance(front, back) / CaveTestStep);
            for (int step = 0; step <= steps; step++)
            {
                if (clearance.InCave(Vector3.Lerp(front, back, step / (float)Mathf.Max(1, steps)))) return true;
            }
            return false;
        }

        // Lowest height limit of the openings at a world XZ position.
        private static float HeightLimit(IReadOnlyList<RockFaceOpening> openings, float x, float z)
        {
            float limit = float.MaxValue;
            if (openings == null) return limit;
            for (int index = 0; index < openings.Count; index++)
            {
                limit = Mathf.Min(limit, openings[index].HeightLimit(x, z));
            }
            return limit;
        }

        // From 0, when no near block shows the same side, to 1 at the place of such a block.
        private static float Repetition(in Candidate candidate, CliffWallKit kit, int first, List<Candidate> placed)
        {
            if (kit.RepeatDistance <= 0f) return 0f;
            float nearest = kit.RepeatDistance;
            for (int index = first; index < placed.Count; index++)
            {
                Candidate other = placed[index];
                if (other.View != candidate.View || other.Flipped != candidate.Flipped) continue;
                nearest = Mathf.Min(nearest, Vector3.Distance(other.Position, candidate.Position));
            }
            return 1f - nearest / kit.RepeatDistance;
        }
    }
}
