using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Geology
{
    /// <summary>
    /// Settings of a rock arch that is built from solid rock prefabs, for example the prefabs of the kit formations.
    /// Rings of rocks follow the arch spline. Half Width and Half Depth of the arch set the cross section.
    /// </summary>
    [Serializable]
    public sealed class RockArchKit
    {
        [Tooltip("Solid rock prefabs that show all sides.")]
        public List<GameObject> Pieces = new();
        [Tooltip("Smallest and largest scale of a rock at the feet. The rocks near the crown are smaller by the Crown " +
                 "Scale of the block settings.")]
        public Vector2 BlockScale = new(5f, 18f);
        [Range(1f, 3f), Tooltip("How fast the rocks get smaller toward the crown. 1 = the rock size follows the " +
                                "thickness. Larger values give larger rocks at the feet than at the crown.")]
        public float SizeFalloff = 1.6f;
        [Range(0f, 0.7f), Tooltip("Share of its size that a rock overlaps its neighbours. Larger values give more " +
                                  "rocks and fewer gaps.")]
        public float Overlap = 0.4f;
        [Range(0f, 0.8f), Tooltip("Share of its size that the center of a rock is inside the arch outline. " +
                                  "0 = the rock center is on the outline.")]
        public float Inset = 0.3f;
        [Range(0f, 0.9f), Tooltip("Size of a second ring of rocks inside the outer ring, as a share of the cross " +
                                  "section. It closes the view through the gaps. 0 = no inner ring.")]
        public float InnerRing = 0.5f;
        [Min(0.5f), Tooltip("Scale of the inner rocks, as a multiple of the outer rock scale.")]
        public float InnerScale = 1f;

        [Header("Irregular Form")]
        [Range(0f, 0.6f), Tooltip("Slow sideways and in-plane bends of the arch, as a share of Half Width. " +
                                  "The feet do not move.")]
        public float Wander = 0.3f;
        [Range(0f, 0.6f), Tooltip("Slow random change of the cross section size along the arch, as a share of its " +
                                  "size. Width and depth change apart.")]
        public float Swell = 0.3f;
        [Range(0f, 0.6f), Tooltip("Random outward and inward move of groups of rocks, as a share of the cross " +
                                  "section size.")]
        public float Lumps = 0.3f;
        [Min(10f), Tooltip("Typical length of the bends, the size changes and the rock groups along the arch, " +
                           "in meters.")]
        public float NoiseLength = 300f;

        [Header("Taper And Break")]
        [Range(0.2f, 1f), Tooltip("Shape of the taper from the feet to the Crown Scale. 1 = the taper is slow near the " +
                                  "feet. Smaller values make the arch thinner sooner.")]
        public float TaperPower = 0.6f;
        [Range(0f, 0.6f), Tooltip("Share of the arch length that is broken away near the crown. Each side then tapers " +
                                  "to its own tip. 0 = a complete arch.")]
        public float BreakGap;
        [Range(-0.3f, 0.3f), Tooltip("Move of the break along the arch, as a share of the arch length. Positive values " +
                                     "let the first foot reach farther.")]
        public float BreakShift;

        [Header("Layers")]
        [Range(0f, 1f), Tooltip("Mix between a smooth taper of the thickness (0) and layers with steps in thickness " +
                                "(1). The steps follow the taper from the feet to the Crown Scale.")]
        public float Layering = 1f;
        [Tooltip("Smallest and largest length of a layer along the arch, in meters.")]
        public Vector2 LayerLength = new(80f, 220f);
        [Range(0f, 0.3f), Tooltip("Random change of the thickness of each layer, as a share of its thickness.")]
        public float LayerJitter = 0.06f;
        [Range(0.02f, 0.5f), Tooltip("Largest drop of thickness from one layer to the next, as a share of the " +
                                     "thickness. Smaller values give more and smaller steps.")]
        public float LayerMaxStep = 0.12f;
        [Range(0f, 1.5f), Tooltip("Largest move of a layer step along the arch, as a share of the longest layer. The " +
                                  "move changes around the arch, so the steps are not rings.")]
        public float LayerStagger = 0.8f;

        [Header("Detail Rocks")]
        [Tooltip("Smaller rock prefabs on the outside of the arch. Empty = the Pieces.")]
        public List<GameObject> DetailPieces = new();
        [Range(0f, 1f), Tooltip("Share of the outer surface that small rocks cover. More small rocks lie near the " +
                                "feet. 0 = no small rocks.")]
        public float DetailDensity = 0.35f;
        [Tooltip("Smallest and largest scale of a small rock, as a share of the scale of the outer rocks.")]
        public Vector2 DetailScale = new(0.15f, 0.35f);

        /// <summary>The pieces and the detail pieces in one list. The cache file holds the places in this list.</summary>
        public List<GameObject> AllPieces()
        {
            var all = new List<GameObject>(Pieces);
            foreach (GameObject piece in DetailPieces)
            {
                if (piece && !all.Contains(piece)) all.Add(piece);
            }
            return all;
        }
        [Range(0f, 0.5f), Tooltip("Largest random move of a rock from its place in the ring, as a share of the space " +
                                  "between rocks.")]
        public float Jitter = 0.3f;
        [Range(0f, 45f), Tooltip("Largest random turn of a rock around the outward direction, in degrees.")]
        public float Turn = 35f;
        [Range(0f, 30f), Tooltip("Largest random tilt of a rock, in degrees.")]
        public float Tilt = 10f;
        [Range(0f, 1f), Tooltip("Share of the rocks that show their back side outward.")]
        public float FlipChance = 0.5f;
        public int Seed = 1;
    }

    /// <summary>
    /// Places the rocks of a kit arch. Each ring of rocks goes around the cross section of the arch at one distance
    /// along the spline. The rings use the frames of the block arch, so a kit arch has the same path and feet.
    /// </summary>
    internal static class RockKitArchBuilder
    {
        // A larger arch is a wrong setting. The builder stops before it makes too many instances.
        private const int MaximumRocks = 40000;
        private const int SmallestRing = 4;
        // The golden ratio turns each ring, so the rocks of neighbour rings do not form rows along the arch.
        private const float RingTurn = 0.618034f;
        // The rings are spaced for a rock smaller than the mean, so rings of small rocks still meet their neighbours.
        private const float SpacingSize = 0.3f;

        /// <summary>The rock placements of a kit arch, in world space.</summary>
        /// <param name="detailPieces">Pieces of the small rocks on the outside.</param>
        internal static List<CliffWallKitBuilder.Placement> Build(SplineContainer spline, float halfWidth,
            float halfDepth, RockArchBlocks blocks, RockArchKit kit, List<CliffWallKitPiece> pieces,
            List<CliffWallKitPiece> detailPieces)
        {
            var result = new List<CliffWallKitBuilder.Placement>();
            if (pieces.Count == 0) return result;

            RockArchBuilder.ArchPath path = RockArchBuilder.SamplePath(spline, blocks);
            float pieceSize = 0f;
            foreach (CliffWallKitPiece piece in pieces)
            {
                Vector3 size = piece.Max - piece.Min;
                pieceSize += (size.x + size.y + size.z) / (3f * pieces.Count);
            }
            float smallest = Mathf.Max(0.1f, Mathf.Min(kit.BlockScale.x, kit.BlockScale.y));
            float largest = Mathf.Max(smallest, Mathf.Max(kit.BlockScale.x, kit.BlockScale.y));
            var random = new System.Random(kit.Seed);

            AddLayer(result, path, halfWidth, halfDepth, 1f, 1f, smallest, largest, pieceSize, blocks, kit, pieces,
                random);
            if (kit.InnerRing > 0f)
            {
                AddLayer(result, path, halfWidth, halfDepth, kit.InnerRing, kit.InnerScale, smallest, largest,
                    pieceSize, blocks, kit, pieces, random);
            }
            if (kit.DetailDensity > 0f && detailPieces.Count > 0)
            {
                AddDetail(result, path, halfWidth, halfDepth, smallest, largest, pieceSize, blocks, kit, detailPieces,
                    random);
            }
            return result;
        }

        // Small rocks half in the outer surface. They break up the repeated outer rocks and read as weathered rock.
        // The form noise is the same as for the outer layer, so the small rocks follow the outer surface.
        private static void AddDetail(List<CliffWallKitBuilder.Placement> result, RockArchBuilder.ArchPath path,
            float halfWidth, float halfDepth, float smallest, float largest, float pieceSize, RockArchBlocks blocks,
            RockArchKit kit, List<CliffWallKitPiece> pieces, System.Random random)
        {
            float detailSize = 0f;
            foreach (CliffWallKitPiece piece in pieces)
            {
                Vector3 size = piece.Max - piece.Min;
                detailSize += (size.x + size.y + size.z) / (3f * pieces.Count);
            }
            float lowShare = Mathf.Max(0.01f, Mathf.Min(kit.DetailScale.x, kit.DetailScale.y));
            float highShare = Mathf.Max(lowShare, Mathf.Max(kit.DetailScale.x, kit.DetailScale.y));
            var noise = new FormNoise(kit, halfWidth, halfDepth, path.Length, blocks);
            float start = -path.Extension * path.Step;
            float end = path.Length + path.Extension * path.Step;
            float distance = start;
            while (distance <= end)
            {
                if (noise.InGap(distance))
                {
                    distance += Mathf.Max(1f, detailSize * lowShare);
                    continue;
                }
                float section = noise.Section(distance);
                float mainScale = 0.5f * (smallest + largest) * SizeShare(section, kit);
                float spacing = Mathf.Max(0.5f, detailSize * mainScale * 0.5f * (lowShare + highShare));
                noise.Sample(distance, out Vector2 bend, out float widthScale, out float depthScale);
                float width = halfWidth * section * widthScale;
                float depth = halfDepth * section * depthScale;
                int count = Mathf.Max(SmallestRing, Mathf.CeilToInt(EllipsePerimeter(width, depth) / spacing));
                path.Evaluate(distance, out Vector3 center, out Vector3 side, out Vector3 up);
                center += side * bend.x + up * bend.y;
                // More small rocks near the feet, where weathered rock collects.
                float fromFoot = Mathf.Min(distance, path.Length - distance) / Mathf.Max(1f, 0.5f * path.Length);
                float keep = Mathf.Clamp01(kit.DetailDensity * (1.6f - Mathf.Clamp01(fromFoot)));
                for (int index = 0; index < count; index++)
                {
                    if (random.NextDouble() > keep) continue;
                    float angle = (index + (float)random.NextDouble()) / count * 2f * Mathf.PI;
                    float cos = Mathf.Cos(angle);
                    float sin = Mathf.Sin(angle);
                    float local = noise.Section(distance, cos, sin) / Mathf.Max(0.01f, section);
                    float localScale = 0.5f * (smallest + largest) * SizeShare(section * local, kit);
                    float mainSize = pieceSize * localScale;
                    float scale = localScale * Range(random, lowShare, highShare);
                    Vector3 outward = (side * (cos / width) + up * (sin / depth)).normalized;
                    float lump = noise.Lump(distance, cos, sin) * Mathf.Min(width, depth);
                    // The outer face of the outer rocks is about (0.5 - Inset) of their size past the outline.
                    float surface = lump + (0.5f - kit.Inset) * mainSize - 0.3f * detailSize * scale;
                    Vector3 position = center + (side * (cos * width) + up * (sin * depth)) * local + outward * surface;
                    result.Add(new CliffWallKitBuilder.Placement
                    {
                        Prefab = pieces[random.Next(pieces.Count)].Prefab,
                        Position = position,
                        Rotation = Quaternion.Euler(Range(random, 0f, 360f), Range(random, 0f, 360f),
                            Range(random, 0f, 360f)),
                        Scale = scale
                    });
                    if (result.Count > MaximumRocks)
                    {
                        throw new InvalidOperationException(
                            $"The kit arch needs more than {MaximumRocks} rocks. Lower the Detail Density.");
                    }
                }
                distance += spacing * Range(random, 0.75f, 1.15f);
            }
        }

        // One layer of rings along the whole arch, the feet included.
        private static void AddLayer(List<CliffWallKitBuilder.Placement> result, RockArchBuilder.ArchPath path,
            float halfWidth, float halfDepth, float radial, float scaleFactor, float smallest, float largest,
            float pieceSize, RockArchBlocks blocks, RockArchKit kit, List<CliffWallKitPiece> pieces,
            System.Random random)
        {
            float start = -path.Extension * path.Step;
            float end = path.Length + path.Extension * path.Step;
            float spacingShare = Mathf.Max(0.3f, 1f - kit.Overlap);
            var noise = new FormNoise(kit, halfWidth, halfDepth, path.Length, blocks);
            float distance = start;
            int ring = 0;
            while (distance <= end)
            {
                if (noise.InGap(distance))
                {
                    distance += Mathf.Max(1f, pieceSize * smallest);
                    continue;
                }
                float section = noise.Section(distance);
                float spacingScale = Mathf.Lerp(smallest, largest, SpacingSize) * SizeShare(section, kit) * scaleFactor;
                float spacing = Mathf.Max(0.5f, pieceSize * spacingScale * spacingShare);
                noise.Sample(distance, out Vector2 bend, out float widthScale, out float depthScale);
                float width = halfWidth * section * radial * widthScale;
                float depth = halfDepth * section * radial * depthScale;
                int count = Mathf.Max(SmallestRing, Mathf.CeilToInt(EllipsePerimeter(width, depth) / spacing));
                path.Evaluate(distance, out Vector3 center, out Vector3 side, out Vector3 up);
                center += side * bend.x + up * bend.y;
                float phase = ring * RingTurn;
                for (int index = 0; index < count; index++)
                {
                    float slot = index + phase + Range(random, -kit.Jitter, kit.Jitter);
                    float angle = slot / count * 2f * Mathf.PI;
                    float cos = Mathf.Cos(angle);
                    float sin = Mathf.Sin(angle);
                    // The layer steps are at other distances on other sides of the arch.
                    float local = noise.Section(distance, cos, sin) / Mathf.Max(0.01f, section);
                    float scale = Range(random, smallest, largest) * SizeShare(section * local, kit) * scaleFactor;
                    float size = pieceSize * scale;
                    // The outward direction is the normal of the elliptic cross section at this angle.
                    Vector3 outward = (side * (cos / width) + up * (sin / depth)).normalized;
                    float lump = noise.Lump(distance, cos, sin) * Mathf.Min(width, depth);
                    float along = Range(random, -kit.Jitter, kit.Jitter) * spacing;
                    Vector3 position = center + (side * (cos * width) + up * (sin * depth)) * local +
                                       outward * (lump - kit.Inset * size);
                    path.Evaluate(Mathf.Clamp(distance + along, start, end), out Vector3 shifted, out _, out _);
                    position += shifted - center + side * bend.x + up * bend.y;

                    result.Add(new CliffWallKitBuilder.Placement
                    {
                        Prefab = pieces[random.Next(pieces.Count)].Prefab,
                        Position = position,
                        Rotation = Orientation(outward, Vector3.Cross(side, up), kit, random),
                        Scale = scale
                    });
                    if (result.Count > MaximumRocks)
                    {
                        throw new InvalidOperationException(
                            $"The kit arch needs more than {MaximumRocks} rocks. Increase the Block Scale.");
                    }
                }
                // A random ring step, so the rings do not form an even pattern along the arch.
                distance += spacing * Range(random, 0.75f, 1.15f);
                ring++;
            }
        }

        // Slow changes of the arch form along its length: bends, cross section size and groups of rocks. The bends and the
        // size changes fade to zero at the feet, so the feet stay where the spline puts them.
        private readonly struct FormNoise
        {
            private readonly float _wanderWidth;
            private readonly float _wanderDepth;
            private readonly float _swell;
            private readonly float _lumps;
            private readonly float _frequency;
            private readonly float _length;
            private readonly Vector2 _offset;
            private readonly float _crownScale;
            private readonly float _taperPower;
            // The broken part of the arch, as distances along it. Both are the middle for a complete arch.
            private readonly float _gapStart;
            private readonly float _gapEnd;
            private readonly float _layering;
            private readonly float _stagger;
            // The layers from each foot: the distance of each layer start from the foot and the layer thickness.
            private readonly float[] _startsA;
            private readonly float[] _scalesA;
            private readonly float[] _startsB;
            private readonly float[] _scalesB;

            public FormNoise(RockArchKit kit, float halfWidth, float halfDepth, float length, RockArchBlocks blocks)
            {
                _wanderWidth = kit.Wander * halfWidth;
                _wanderDepth = 0.6f * kit.Wander * halfDepth;
                _swell = kit.Swell;
                _lumps = kit.Lumps;
                _frequency = 1f / Mathf.Max(10f, kit.NoiseLength);
                _length = Mathf.Max(1f, length);
                var random = new System.Random(kit.Seed * 31 + 17);
                _offset = new Vector2((float)random.NextDouble() * 1000f, (float)random.NextDouble() * 1000f);
                _crownScale = blocks.CrownScale;
                _taperPower = Mathf.Clamp(kit.TaperPower, 0.2f, 1f);
                float middle = Mathf.Clamp(0.5f + kit.BreakShift, 0.2f, 0.8f) * _length;
                float halfGap = 0.5f * Mathf.Clamp(kit.BreakGap, 0f, 0.6f) * _length;
                _gapStart = Mathf.Max(0.1f * _length, middle - halfGap);
                _gapEnd = Mathf.Min(0.9f * _length, middle + halfGap);
                _layering = kit.Layering;
                _stagger = kit.LayerStagger * Mathf.Max(kit.LayerLength.x, kit.LayerLength.y);
                var layerRandom = new System.Random(kit.Seed * 53 + 5);
                CreateLayers(kit, _gapStart, _crownScale, _taperPower, layerRandom, out _startsA, out _scalesA);
                CreateLayers(kit, _length - _gapEnd, _crownScale, _taperPower, layerRandom, out _startsB, out _scalesB);
            }

            /// <summary>True in the broken part of the arch, which has no rocks.</summary>
            public bool InGap(float distance)
            {
                return distance > _gapStart && distance < _gapEnd;
            }

            // The size of the cross section of a ring: the smooth taper, mixed with the layer steps.
            public float Section(float distance)
            {
                return Section(distance, 0f);
            }

            // The size of the cross section on one side of the arch. The steps move along the arch with the angle.
            public float Section(float distance, float cos, float sin)
            {
                float x = distance * _frequency * 0.5f;
                float shift = _stagger * (2f * Mathf.PerlinNoise(_offset.x + 50f + 0.9f * cos + x,
                    _offset.y + 77f + 0.9f * sin) - 1f);
                return Section(distance, shift);
            }

            private float Section(float distance, float shift)
            {
                bool sideB = distance > 0.5f * (_gapStart + _gapEnd);
                float reach = sideB ? _length - _gapEnd : _gapStart;
                float smooth = Taper(sideB ? _length - distance : distance, reach, _crownScale, _taperPower);
                if (_layering <= 0f) return smooth;
                float fromFoot = (sideB ? _length - distance : distance) + shift;
                float[] starts = sideB ? _startsB : _startsA;
                float[] scales = sideB ? _scalesB : _scalesA;
                int layer = 0;
                while (layer + 1 < starts.Length && starts[layer + 1] <= fromFoot) layer++;
                return Mathf.Lerp(smooth, scales[layer], _layering);
            }

            // The thickness from a foot to the tip of its side: 1 at the foot, the crown scale at the tip.
            private static float Taper(float fromFoot, float reach, float crownScale, float power)
            {
                float along = Mathf.Clamp01(fromFoot / Mathf.Max(1f, reach));
                return Mathf.Lerp(1f, crownScale, Mathf.Pow(Mathf.Sin(0.5f * Mathf.PI * along), power));
            }

            // Layers from a foot to the tip of its side. Each layer has the taper value at its start, so the thickness
            // steps down.
            private static void CreateLayers(RockArchKit kit, float reach, float crownScale, float power,
                System.Random random, out float[] starts, out float[] scales)
            {
                float shortest = Mathf.Max(10f, Mathf.Min(kit.LayerLength.x, kit.LayerLength.y));
                float longest = Mathf.Max(shortest, Mathf.Max(kit.LayerLength.x, kit.LayerLength.y));
                var startList = new List<float>();
                var scaleList = new List<float>();
                float start = 0f;
                float previous = 0f;
                float keep = 1f - Mathf.Clamp(kit.LayerMaxStep, 0.02f, 0.5f);
                while (start < reach)
                {
                    float jitter = 1f + kit.LayerJitter * (2f * (float)random.NextDouble() - 1f);
                    // A layer is never much thinner than the layer below it, so no step opens a gap.
                    float scale = Mathf.Max(Taper(start, reach, crownScale, power) * jitter, previous * keep);
                    previous = scale;
                    startList.Add(start);
                    scaleList.Add(scale);
                    start += shortest + (float)random.NextDouble() * (longest - shortest);
                }
                starts = startList.ToArray();
                scales = scaleList.ToArray();
            }

            public void Sample(float distance, out Vector2 bend, out float widthScale, out float depthScale)
            {
                float fade = Mathf.Sin(Mathf.Clamp01(distance / _length) * Mathf.PI);
                float x = distance * _frequency;
                bend = new Vector2(Signed(x, 0f) * _wanderWidth, Signed(x, 7f) * _wanderDepth) * fade;
                widthScale = Mathf.Max(0.3f, 1f + _swell * Signed(x, 13f));
                depthScale = Mathf.Max(0.3f, 1f + _swell * Signed(x, 19f));
            }

            // A share of the cross section size. The angle maps to a circle in the noise, so the value has no seam.
            public float Lump(float distance, float cos, float sin)
            {
                float x = distance * _frequency * 2f;
                return _lumps * (2f * Mathf.PerlinNoise(_offset.x + x + 1.2f * cos, _offset.y + 31f + 1.2f * sin) - 1f);
            }

            private float Signed(float x, float row)
            {
                return 2f * Mathf.PerlinNoise(_offset.x + x, _offset.y + row) - 1f;
            }
        }

        // The long axis of a rock goes along the arch, and its front faces out. A random turn, flip and tilt follow.
        private static Quaternion Orientation(Vector3 outward, Vector3 tangent, RockArchKit kit, System.Random random)
        {
            Vector3 along = tangent - outward * Vector3.Dot(tangent, outward);
            if (along.sqrMagnitude < 1e-6f) along = Vector3.Cross(outward, Vector3.right);
            Quaternion rotation = Quaternion.LookRotation(outward, along.normalized);
            rotation *= Quaternion.AngleAxis(Range(random, -kit.Turn, kit.Turn), Vector3.forward);
            if (random.NextDouble() < kit.FlipChance) rotation *= Quaternion.AngleAxis(180f, Vector3.up);
            var tiltAxis = new Vector3(Range(random, -1f, 1f), Range(random, -1f, 1f), 0f);
            if (tiltAxis.sqrMagnitude > 1e-4f) rotation *= Quaternion.AngleAxis(Range(random, 0f, kit.Tilt), tiltAxis);
            return rotation;
        }

        // The share of the full rock scale for a cross section of this size (1 at the feet).
        private static float SizeShare(float section, RockArchKit kit)
        {
            return Mathf.Pow(Mathf.Max(0.01f, section), Mathf.Max(1f, kit.SizeFalloff));
        }

        // Ramanujan's approximation of the perimeter of an ellipse.
        private static float EllipsePerimeter(float a, float b)
        {
            return Mathf.PI * (3f * (a + b) - Mathf.Sqrt((3f * a + b) * (a + 3f * b)));
        }

        private static float Range(System.Random random, float minimum, float maximum)
        {
            return minimum + (float)random.NextDouble() * (maximum - minimum);
        }
    }
}
