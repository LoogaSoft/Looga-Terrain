using System;
using System.Collections.Generic;
using UnityEngine;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>Settings of the kit mode of a rock formation: stacks of solid rock prefabs inside the outline.</summary>
    [Serializable]
    public sealed class RockFormationKit
    {
        [Tooltip("Solid rock prefabs that show all sides.")]
        public List<GameObject> Pieces = new();
        [Tooltip("Smallest and largest scale of a block on a formation of the full height. Lower formations have smaller " +
                 "blocks.")]
        public Vector2 BlockScale = new(1.5f, 2.5f);
        [Min(1f), Tooltip("Height of a formation whose blocks have the block scale, in meters.")]
        public float FullHeight = 11f;
        [Range(0.2f, 1f), Tooltip("Scale of the blocks that close the open corners of the outline, as a share of the block " +
                                  "scale.")]
        public float FillShare = 0.7f;
        [Range(0f, 0.7f), Tooltip("Share of the height of a block that the block below it overlaps.")]
        public float RowOverlap = 0.35f;
        [Tooltip("Smallest and largest step of a lower block out of the formation, in meters.")]
        public Vector2 LedgeStep = new(-0.4f, 1.8f);
        [Range(0f, 45f), Tooltip("Largest random turn of a block away from the joints of the formation, in degrees.")]
        public float Turn = 18f;
        [Range(0f, 20f), Tooltip("Largest random tilt of a block, in degrees.")]
        public float Tilt = 5f;
        [Range(0f, 1f), Tooltip("Share of the blocks that are turned upside down.")]
        public float FlipChance = 0.3f;
        public int Seed = 1;
    }

    /// <summary>
    /// Places the stacks of the kit mode of a rock formation. It fills the outline with as few large blocks as it can and then
    /// closes the open corners with some smaller blocks. The sides of the blocks follow one joint direction, so the blocks
    /// read as one rock that broke along its joints. The outline, the rim heights and the block height rules are those of the
    /// block mode.
    /// </summary>
    internal static class RockKitFormationBuilder
    {
        private const int Attempts = 8;
        private const int StackLimit = 16;
        private const float SmallestScale = 0.3f;
        // A formation higher than the tall height, in meters, has blocks up to the largest scale.
        private const float TallHeight = 30f;
        private const float LargestScale = 1.8f;
        // Distance between the tested centers, in meters, and the largest number of them on a side.
        private const float CellSize = 1.5f;
        private const int MaximumCells = 220;
        // Share of the width of a block that counts as its radius on the ground. The rocks taper and have round corners, so a
        // larger share opens gaps between them.
        private const float RadiusShare = 0.36f;
        // Least distance of a center inside the outline, as a share of the radius.
        private const float Inset = 1f;
        // Share of its width that a block can stand past the outline.
        private const float Overshoot = 0.14f;
        private const int Passes = 3;
        // Cost of block area past the outline, and random share of the gain, so the blocks do not form rows.
        private const float OutsideCost = 1.1f;
        private const float GainNoise = 0.2f;
        // Least new area of a block, as a share of its area.
        private const float LargeGain = 0.38f;
        private const float SmallGain = 0.5f;
        private const int MaximumStacks = 200;
        // Number of formation widths that the blocks of a small formation span.
        private const float WidthsAcross = 1.2f;
        private const float PillarRise = 0.4f;
        // A block that reaches this share of the stack height stands alone, so no joint opens between stacked blocks. Its
        // scale can grow by the stretch to reach it.
        private const float AloneShare = 1.22f;
        private const float AloneTarget = 1.38f;
        private const float Stretch = 1.4f;
        // Scales of the rocks that close gaps, as shares of the mean block scale. The least gap that gets a rock is a share
        // of the volume of that rock, so the gaps get few large rocks.
        private static readonly float[] GapScales = { 1f, 0.7f };
        private const float LeastGap = 0.03f;
        // Blocks that a new block must not repeat.
        private const int RepeatMemory = 10;

        private struct Choice
        {
            public CliffWallKitPiece Piece;
            public Quaternion Rotation;
            public float Scale;
            public float Low;
            public float High;
            public int Look;
            public float Score;
        }

        /// <summary>The placements of a formation.</summary>
        /// <param name="outline">World points of the closed outline.</param>
        /// <param name="heights">Rim height above the ground at each point.</param>
        internal static List<CliffWallKitBuilder.Placement> Build(Vector3[] outline, float[] heights, RockFormationKit kit,
            RockBlockShape shape, List<CliffWallKitPiece> pieces, IRockFaceGroundReader ground)
        {
            var result = new List<CliffWallKitBuilder.Placement>();
            if (pieces.Count == 0) return result;

            Vector2 min = new(float.MaxValue, float.MaxValue);
            Vector2 max = new(float.MinValue, float.MinValue);
            float meanHeight = 0f;
            for (int index = 0; index < outline.Length; index++)
            {
                var point = new Vector2(outline[index].x, outline[index].z);
                min = Vector2.Min(min, point);
                max = Vector2.Max(max, point);
                float height = heights[index];
                // The tops of a formation with a top level do not follow the ground.
                if (shape.TopLevel > 0f && ground.TrySampleHeight(point.x, point.y, out float outlineGround))
                {
                    height = Mathf.Max(height, shape.TopLevel - outlineGround);
                }
                meanHeight += height / outline.Length;
            }
            float grow = shape.OutlineGrow;
            Vector2 size = max - min + Vector2.one * (2f * grow);
            float pieceWidth = WidthOf(pieces);
            float mean = (kit.BlockScale.x + kit.BlockScale.y) * 0.5f;
            float baseScale = Mathf.Min(meanHeight / kit.FullHeight,
                Mathf.Min(size.x, size.y) / (WidthsAcross * pieceWidth * mean));
            float largest = Mathf.Lerp(1f, LargestScale, Mathf.InverseLerp(TallHeight, 3f * TallHeight, meanHeight));
            baseScale = Mathf.Clamp(baseScale, SmallestScale, largest);

            var random = new System.Random(Hash(kit.Seed, 7, 13));
            float joint = (float)random.NextDouble() * 90f;
            float form = Mathf.Max(12f, Mathf.Min(size.x, size.y) * 0.45f);
            var looks = new List<int>();
            var placed = new List<Choice>();
            float highest = float.MinValue;
            Vector2 start = min - Vector2.one * grow;
            float cell = Mathf.Max(CellSize, Mathf.Max(size.x, size.y) / MaximumCells);
            int columns = Mathf.CeilToInt(size.x / cell) + 1;
            int rows = Mathf.CeilToInt(size.y / cell) + 1;
            var inside = new float[columns * rows];
            var nears = new int[columns * rows];
            for (int index = 0; index < inside.Length; index++)
            {
                inside[index] = Inside(outline, start + new Vector2(index % columns, index / columns) * cell,
                    out nears[index]) + grow;
            }
            var covered = new bool[inside.Length];
            // Large blocks first, then smaller blocks in the open corners.
            for (int pass = 0; pass < Passes; pass++)
            {
                float share = Mathf.Pow(kit.FillShare, pass);
                for (int stack = 0; stack < MaximumStacks; stack++)
                {
                    float scale = baseScale * Range(random, kit.BlockScale.x, kit.BlockScale.y) * share;
                    float radius = pieceWidth * scale * RadiusShare;
                    int best = FindPlace(inside, covered, columns, rows, cell, radius, kit.Seed + stack * 31 + pass * 977,
                        pass == 0 ? LargeGain : SmallGain);
                    if (best < 0) break;

                    Cover(covered, columns, rows, cell, radius, best);
                    Vector2 point = start + new Vector2(best % columns, best / columns) * cell;
                    if (!ground.TrySampleHeight(point.x, point.y, out float foot)) continue;
                    float depth = inside[best] - radius;
                    float edge = Mathf.Clamp01(depth / Mathf.Max(1f, shape.EdgeBand));
                    float cluster = Mathf.PerlinNoise(point.x / form + kit.Seed * 3.7f, point.y / form - kit.Seed * 1.9f);
                    float top = foot + heights[nears[best]] * HeightShare(shape, edge, Mathf.Clamp01(cluster), random);
                    GroundRange(ground, point, radius, foot, out float low, out float high);
                    if (shape.TopLevel > 0f)
                    {
                        float rise = shape.BandRise * (0.6f * (float)random.NextDouble() + 0.4f * Mathf.Clamp01(cluster));
                        top = Mathf.Max(high, shape.TopLevel) + Mathf.Max(0.5f, rise);
                    }
                    Vector2 outward = Outward(outline, point, nears[best]);
                    highest = Mathf.Max(highest, top);
                    float widest = LargestAt(inside[best], pieceWidth);
                    AddStack(point, outward, low, top, joint, scale, widest, kit, pieces, random, looks, placed, result);
                }
            }
            CloseGaps(outline, min, max, grow, pieceWidth * baseScale * kit.BlockScale.y, highest, mean * baseScale, joint,
                kit, pieces, random, looks, placed, ground, result);
            return result;
        }

        // Fills the gaps between the rocks that look like caves with large rocks. The rocks stay under the tops of the rocks
        // around them.
        private static void CloseGaps(Vector3[] outline, Vector2 min, Vector2 max, float grow, float widest, float highest,
            float meanScale, float joint, RockFormationKit kit, List<CliffWallKitPiece> pieces, System.Random random,
            List<int> looks, List<Choice> placed, IRockFaceGroundReader ground, List<CliffWallKitBuilder.Placement> result)
        {
            if (result.Count == 0) return;
            float pieceWidth = WidthOf(pieces);
            float margin = grow + widest * 0.5f;
            var voids = new RockKitVoids(min - Vector2.one * margin, max + Vector2.one * margin, highest, ground);
            for (int index = 0; index < result.Count; index++)
            {
                voids.Add(placed[index].Piece, result[index].Position, result[index].Rotation, result[index].Scale);
            }
            voids.Find();
            OpenVoidVolume = voids.VoidVolume;
            int rocks = 0;
            foreach (float share in GapScales)
            {
                float scale = meanScale * share;
                float width = pieceWidth * scale;
                while (voids.TryFindFill(width, LeastGap * width * width * width, out Vector2 point, out float top))
                {
                    float largest = LargestAt(Inside(outline, point, out int _) + grow, pieceWidth);
                    if (largest < scale || !ground.TrySampleHeight(point.x, point.y, out float foot)) continue;
                    GroundRange(ground, point, width * 0.5f, foot, out float low, out float _);
                    int first = result.Count;
                    AddStack(point, Vector2.zero, low, Mathf.Max(top, foot + 0.5f), joint, scale, largest, kit, pieces,
                        random, looks, placed, result);
                    for (int index = first; index < result.Count; index++)
                    {
                        voids.Add(placed[index].Piece, result[index].Position, result[index].Rotation, result[index].Scale);
                    }
                    voids.Find(point, width);
                    rocks++;
                }
            }
            LastVoidVolume = voids.VoidVolume;
            LastGapRocks = rocks;
        }

        /// <summary>Volume of the gaps of the last build before rocks closed them, in cubic meters. Checks read it.</summary>
        internal static float OpenVoidVolume { get; private set; }
        /// <summary>Volume of the gaps that stayed open in the last build, in cubic meters. Checks read it.</summary>
        internal static float LastVoidVolume { get; private set; }
        /// <summary>Rocks that the last build added to close gaps. Checks read it.</summary>
        internal static int LastGapRocks { get; private set; }

        // The largest scale of a block at a distance inside the outline.
        private static float LargestAt(float inside, float pieceWidth) =>
            inside / Mathf.Max(0.1f, pieceWidth * (0.5f - Overshoot));

        private static float WidthOf(List<CliffWallKitPiece> pieces)
        {
            float width = 0f;
            foreach (CliffWallKitPiece piece in pieces)
            {
                width += 0.5f * (piece.Max.x - piece.Min.x + piece.Max.z - piece.Min.z) / pieces.Count;
            }
            return width;
        }

        // The lowest and the highest ground under a block, so no side of it floats on a slope.
        private static void GroundRange(IRockFaceGroundReader ground, Vector2 point, float radius, float foot, out float low,
            out float high)
        {
            low = foot;
            high = foot;
            for (int side = 0; side < 8; side++)
            {
                float angle = side * Mathf.PI * 0.25f;
                if (!ground.TrySampleHeight(point.x + Mathf.Cos(angle) * radius, point.y + Mathf.Sin(angle) * radius,
                        out float height)) continue;
                low = Mathf.Min(low, height);
                high = Mathf.Max(high, height);
            }
        }

        // The center whose block covers the most open ground inside the outline, or -1 when no block covers enough.
        private static int FindPlace(float[] inside, bool[] covered, int columns, int rows, float cell, float radius, int seed,
            float leastGain)
        {
            int reach = Mathf.CeilToInt(radius / cell);
            float limit = radius * radius / (cell * cell);
            int best = -1;
            float bestScore = 0f;
            for (int centre = 0; centre < inside.Length; centre++)
            {
                // A center near the outline puts most of its block outside.
                if (inside[centre] < radius * Inset) continue;
                int column = centre % columns;
                int row = centre / columns;
                int total = 0;
                int open = 0;
                int outside = 0;
                for (int y = -reach; y <= reach; y++)
                {
                    for (int x = -reach; x <= reach; x++)
                    {
                        if (x * x + y * y > limit) continue;
                        total++;
                        int nearColumn = column + x;
                        int nearRow = row + y;
                        bool within = nearColumn >= 0 && nearColumn < columns && nearRow >= 0 && nearRow < rows;
                        int near = nearColumn + nearRow * columns;
                        if (!within || inside[near] < 0f) outside++;
                        else if (!covered[near]) open++;
                    }
                }
                float gain = (float)open / Mathf.Max(1, total);
                if (gain < leastGain) continue;
                float score = gain - OutsideCost * outside / total + GainNoise * (Hash(seed, column, row) % 1000) / 1000f;
                if (best >= 0 && score <= bestScore) continue;
                best = centre;
                bestScore = score;
            }
            return best;
        }

        private static void Cover(bool[] covered, int columns, int rows, float cell, float radius, int centre)
        {
            int reach = Mathf.CeilToInt(radius / cell);
            float limit = radius * radius / (cell * cell);
            for (int y = -reach; y <= reach; y++)
            {
                for (int x = -reach; x <= reach; x++)
                {
                    int column = centre % columns + x;
                    int row = centre / columns + y;
                    if (x * x + y * y > limit || column < 0 || column >= columns || row < 0 || row >= rows) continue;
                    covered[column + row * columns] = true;
                }
            }
        }

        // Height of a stack as a share of the formation height, as in the block mode.
        private static float HeightShare(RockBlockShape shape, float inside, float cluster, System.Random random)
        {
            float own = (float)random.NextDouble();
            float edge = 1f - inside * inside * (3f - 2f * inside);
            float edgeShare = Mathf.Lerp(shape.EdgeHeightMinimum, 1f, Mathf.Pow((float)random.NextDouble(), 0.7f));
            float share;
            if (shape.HeightIsMinimum)
            {
                share = 1f + shape.HeightVariation * (own + cluster) * Mathf.Lerp(1f, edgeShare, edge);
            }
            else
            {
                share = 1f + shape.HeightVariation * (2f * own - 1f + 2f * cluster - 1f);
                share = Mathf.Lerp(share, Mathf.Min(share, edgeShare), edge);
            }
            if (random.NextDouble() < shape.PillarChance) share += PillarRise;
            return Mathf.Max(0.2f, share);
        }

        // Adds blocks from the top of the stack into the ground.
        private static void AddStack(Vector2 point, Vector2 outward, float foot, float top, float joint, float scale,
            float largest, RockFormationKit kit, List<CliffWallKitPiece> pieces, System.Random random, List<int> looks,
            List<Choice> placed, List<CliffWallKitBuilder.Placement> result)
        {
            float step = 0f;
            for (int level = 0; level < StackLimit && top > foot; level++)
            {
                var best = new Choice { Score = float.MinValue };
                for (int attempt = 0; attempt < Attempts; attempt++)
                {
                    Choice choice = Test(top - foot, joint, scale, largest, kit, pieces, random, looks);
                    if (choice.Score > best.Score)
                    {
                        best = choice;
                    }
                }
                if (level > 0)
                {
                    step += Range(random, kit.LedgeStep.x, kit.LedgeStep.y) * scale;
                }
                Vector2 place = point + outward * step;
                result.Add(new CliffWallKitBuilder.Placement
                {
                    Prefab = best.Piece.Prefab,
                    Position = new Vector3(place.x, top - best.High, place.y),
                    Rotation = best.Rotation,
                    Scale = best.Scale
                });
                placed.Add(best);
                looks.Add(best.Look);
                if (looks.Count > RepeatMemory) looks.RemoveAt(0);
                if (best.High - best.Low >= (top - foot) * AloneShare) return;
                top -= (best.High - best.Low) * (1f - kit.RowOverlap);
            }
        }

        // A random block. A block that reaches from the top deep into the ground alone fits best.
        private static Choice Test(float remaining, float joint, float scale, float largest, RockFormationKit kit,
            List<CliffWallKitPiece> pieces, System.Random random, List<int> looks)
        {
            int pieceIndex = random.Next(pieces.Count);
            int quarter = random.Next(4);
            bool flipped = random.NextDouble() < kit.FlipChance;
            CliffWallKitPiece piece = pieces[pieceIndex];
            // The joint angle is counterclockwise in the XZ plane. A yaw is clockwise.
            float yaw = -joint + quarter * 90f + Range(random, -kit.Turn, kit.Turn);
            Quaternion rotation = Quaternion.Euler(Range(random, -kit.Tilt, kit.Tilt), yaw,
                Range(random, -kit.Tilt, kit.Tilt) + (flipped ? 180f : 0f));
            float low = float.MaxValue;
            float high = float.MinValue;
            foreach (Vector3 vertex in piece.Vertices)
            {
                float y = (rotation * vertex).y;
                low = Mathf.Min(low, y);
                high = Mathf.Max(high, y);
            }
            float tall = (high - low) * scale;
            float stretch = Mathf.Clamp(remaining * AloneTarget / Mathf.Max(0.1f, tall), 1f,
                Mathf.Clamp(largest / scale, 1f, Stretch));
            var choice = new Choice
            {
                Piece = piece,
                Rotation = rotation,
                Scale = scale * stretch,
                Low = low * scale * stretch,
                High = high * scale * stretch,
                Look = pieceIndex * 8 + quarter * 2 + (flipped ? 1 : 0)
            };
            tall *= stretch;
            choice.Score = tall >= remaining * AloneShare
                ? 1f - 0.35f * Mathf.Abs(tall / Mathf.Max(0.1f, remaining) - AloneTarget)
                : -Mathf.Abs(tall - remaining * 0.7f) / Mathf.Max(1f, tall);
            choice.Score += Range(random, 0f, 0.5f);
            for (int index = 0; index < looks.Count; index++)
            {
                if (looks[index] == choice.Look) choice.Score -= 0.6f * (index + 1) / looks.Count;
            }
            return choice;
        }

        // Distance of a point inside the outline, negative outside. Near is the nearest outline point.
        private static float Inside(Vector3[] outline, Vector2 point, out int near)
        {
            bool inside = false;
            float best = float.MaxValue;
            near = 0;
            for (int index = 0, previous = outline.Length - 1; index < outline.Length; previous = index++)
            {
                var a = new Vector2(outline[index].x, outline[index].z);
                var b = new Vector2(outline[previous].x, outline[previous].z);
                if (a.y > point.y != b.y > point.y && point.x < (b.x - a.x) * (point.y - a.y) / (b.y - a.y) + a.x)
                {
                    inside = !inside;
                }
                Vector2 along = b - a;
                float t = along.sqrMagnitude > 1e-8f ? Mathf.Clamp01(Vector2.Dot(point - a, along) / along.sqrMagnitude) : 0f;
                float distance = (point - (a + along * t)).sqrMagnitude;
                if (distance >= best) continue;
                best = distance;
                near = index;
            }
            return Mathf.Sqrt(best) * (inside ? 1f : -1f);
        }

        // The direction out of the formation at a point: from the point to the nearest outline point, or away from it.
        private static Vector2 Outward(Vector3[] outline, Vector2 point, int near)
        {
            Vector2 direction = new Vector2(outline[near].x, outline[near].z) - point;
            if (Inside(outline, point, out int _) < 0f) direction = -direction;
            return direction.sqrMagnitude > 1e-6f ? direction.normalized : Vector2.zero;
        }

        private static float Range(System.Random random, float low, float high)
        {
            return Mathf.Lerp(low, high, (float)random.NextDouble());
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
    }
}
