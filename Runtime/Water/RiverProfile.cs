using System;
using System.Collections.Generic;
using UnityEngine;

namespace LoogaSoft.Terrain.Water
{
    /// <summary>
    /// Settings of a <see cref="RiverProfile"/>. The channel types follow the local slope, as in the Montgomery and
    /// Buffington channel types: pool-riffle, step-pool and cascade.
    /// </summary>
    [Serializable]
    public sealed class RiverProfileSettings
    {
        [Tooltip("Seed of the random pool lengths, widths and depths. Another seed gives another river of the same kind.")]
        public int Seed = 1;

        [Header("Widths")]
        [Tooltip("Full water width of a pool, in metres (lowest, highest).")]
        public Vector2 PoolWidth = new(12f, 16f);
        [Tooltip("Full water width at a riffle, a step or a cascade, in metres (lowest, highest).")]
        public Vector2 ChuteWidth = new(5f, 8f);

        [Header("Depths")]
        [Tooltip("Water depth at the deepest point of a pool, below a step, in metres (lowest, highest).")]
        public Vector2 PoolDepth = new(0.6f, 1f);
        [Tooltip("Water depth on riffles, cascades and at the tail of a pool, in metres (lowest, highest).")]
        public Vector2 RunDepth = new(0.25f, 0.4f);
        [Tooltip("Ground height over the water at the banks, in metres. Gentle reaches use the low end, steep reaches " +
                 "the high end.")]
        public Vector2 BankHeight = new(0.4f, 1.8f);

        [Header("Channel Types")]
        [Tooltip("Below this slope the river forms pools and riffles. 0.015 = 1.5 %.")]
        public float RiffleSlope = 0.015f;
        [Tooltip("Above this slope the river forms cascades. Between the two slopes it forms steps and pools.")]
        public float CascadeSlope = 0.06f;
        [Tooltip("A step at least this high is a waterfall, in metres.")]
        public float FallDrop = 1.5f;
        [Tooltip("Highest drop of one step or cascade, in metres. A steeper reach gets more, shorter pools.")]
        public float MaximumDrop = 4f;

        [Header("Drop")]
        [Tooltip("How much the valley shape moves the drop. 0 = the same slope everywhere, 1 = narrow valley " +
                 "reaches take most of the drop.")]
        [Range(0f, 1f)] public float ValleyInfluence = 0.8f;
        [Tooltip("Random change of the slope along the river. 0 = none, 0.5 = the slope changes by up to half.")]
        [Range(0f, 1f)] public float SlopeVariation = 0.5f;
        [Tooltip("Length of the random slope changes, in metres.")]
        public float VariationLength = 180f;
        [Tooltip("Level water at the start (x) and at the end (y), in metres. Joins to other water stay level.")]
        public Vector2 LevelEnds = new(20f, 60f);

        [Header("Knickpoints")]
        [Tooltip("Share of the drop that falls at a few knickpoints (falls and rapids) at the narrowest valley reaches. " +
                 "0 = none.")]
        [Range(0f, 0.8f)] public float KnickpointShare = 0.35f;
        [Tooltip("Drop of one knickpoint, in metres (lowest, highest).")]
        public Vector2 KnickpointDrop = new(2f, 4f);
        [Tooltip("Shortest distance between two knickpoints, in metres.")]
        public float KnickpointSpacing = 150f;
        [Tooltip("Share of the knickpoints that are rapids. The others are falls.")]
        [Range(0f, 1f)] public float RapidShare = 0.4f;
        [Tooltip("Length of a rapid at a knickpoint, in metres (lowest, highest).")]
        public Vector2 RapidLength = new(12f, 30f);
    }

    /// <summary>Kind of one reach of a <see cref="RiverProfile"/>.</summary>
    public enum RiverReach
    {
        Pool = 0,
        Riffle = 1,
        Step = 2,
        Cascade = 3,
        Fall = 4
    }

    /// <summary>
    /// Water level, width, depth and bank height along a river centre line. The water is level in pools and drops in
    /// riffles, steps, cascades and falls, so the river does not fall at one even slope. The total drop is shared
    /// along the river by a weight for each station, for example the narrowness of the valley.
    /// </summary>
    public sealed class RiverProfile
    {
        // A place where the river drops more: a fall or a rapid.
        private struct Knickpoint
        {
            public float Station;
            public float Drop;
            public bool Rapid;
            public float Length;
        }

        /// <summary>One reach: a level pool or a drop.</summary>
        public struct Reach
        {
            public RiverReach Kind;
            public float Start;
            public float End;
            public float Drop;
        }

        // Pool length in pool widths for each channel type (lowest, highest).
        private static readonly Vector2 RifflePoolLength = new(3f, 5f);
        private static readonly Vector2 StepPoolLength = new(1.2f, 2.5f);
        private static readonly Vector2 CascadePoolLength = new(0.8f, 1.5f);
        // Length of a drop in metres: riffles in chute widths, the others in metres (lowest, highest).
        private static readonly Vector2 RiffleLength = new(1.5f, 2.5f);
        private static readonly Vector2 StepLength = new(1.5f, 3f);
        private static readonly Vector2 CascadeLength = new(4f, 10f);
        // Shortest pool in metres. A shorter pool cannot hold the plunge below a step.
        private const float MinimumPool = 6f;
        // The slope of a reach is read over this distance ahead, in metres.
        private const float SlopeWindow = 60f;
        // The weight is averaged over this distance, in metres, so single narrow spots do not make a step.
        private const float WeightSmoothing = 60f;
        // Lowest weight of a station, so wide valley reaches still fall a little.
        private const float MinimumWeight = 0.15f;
        // The deepest point of a pool lies at this share of its length after the step above it.
        private const float PlungePosition = 0.25f;
        // Water depth at the lip of a step, in metres.
        private const float LipDepth = 0.15f;
        // Knickpoints keep this distance from the level ends, in metres.
        private const float KnickpointMargin = 30f;
        // Random change of the knickpoint scores, so equal valley reaches do not always give the first station.
        private const float KnickpointJitter = 0.05f;
        // A pool narrows to the next drop over at most this distance at each end, in metres.
        private const float PoolTaper = 8f;
        // Widths are averaged over this distance, in metres, so the bank line has no corners.
        private const float WidthSmoothing = 2f;

        private readonly List<Reach> _reaches = new();

        /// <summary>Distance of each station along the centre line, in metres, from 0 to the length.</summary>
        public float[] Stations { get; private set; } = Array.Empty<float>();
        /// <summary>Water level at each station, in metres.</summary>
        public float[] Level { get; private set; } = Array.Empty<float>();
        /// <summary>Half the water width at each station, in metres.</summary>
        public float[] HalfWidth { get; private set; } = Array.Empty<float>();
        /// <summary>Water depth over the bed at each station, in metres.</summary>
        public float[] Depth { get; private set; } = Array.Empty<float>();
        /// <summary>Ground height over the water at the banks at each station, in metres.</summary>
        public float[] Bank { get; private set; } = Array.Empty<float>();
        /// <summary>Kind of reach at each station.</summary>
        public RiverReach[] Kind { get; private set; } = Array.Empty<RiverReach>();
        /// <summary>The reaches from the start to the end.</summary>
        public IReadOnlyList<Reach> Reaches => _reaches;

        /// <summary>
        /// Builds the profile.
        /// </summary>
        /// <param name="stations">Distances along the centre line in metres, increasing, first 0.</param>
        /// <param name="startLevel">Water level at the start, in metres.</param>
        /// <param name="endLevel">Water level at the end, in metres. A higher end level than the start gives level water.</param>
        /// <param name="weights">Share of the drop at each station, or null for the same share everywhere.</param>
        public static RiverProfile Build(float[] stations, float startLevel, float endLevel, float[] weights,
            RiverProfileSettings settings)
        {
            var profile = new RiverProfile();
            if (stations == null || stations.Length < 2 || settings == null) return profile;

            profile.Stations = (float[])stations.Clone();
            var random = new System.Random(settings.Seed);
            float totalDrop = Mathf.Max(0f, startLevel - endLevel);
            float[] valley = ValleyWeight(stations, weights, settings);
            List<Knickpoint> knickpoints = ChooseKnickpoints(stations, valley, totalDrop, settings, random);
            float[] spread = SpreadDrop(stations, valley, totalDrop - SumDrop(knickpoints), settings);
            float[] target = AddKnickpoints(stations, spread, knickpoints);
            profile.BuildReaches(target, spread, knickpoints, settings, random);
            profile.FillStations(startLevel, settings, random);
            return profile;
        }

        // The valley share of each station, averaged along the river.
        private static float[] ValleyWeight(float[] stations, float[] weights, RiverProfileSettings settings)
        {
            int count = stations.Length;
            var weight = new float[count];
            for (int index = 0; index < count; index++)
            {
                float valley = weights != null && index < weights.Length ? Mathf.Max(0f, weights[index]) : 1f;
                weight[index] = Mathf.Lerp(1f, valley, settings.ValleyInfluence);
            }
            return Smooth(stations, weight, WeightSmoothing);
        }

        // Knickpoints at the highest valley weights, at least the knickpoint spacing apart and away from the level
        // ends. Their drops add up to the knickpoint share of the total drop.
        private static List<Knickpoint> ChooseKnickpoints(float[] stations, float[] valley, float totalDrop,
            RiverProfileSettings settings, System.Random random)
        {
            var knickpoints = new List<Knickpoint>();
            float share = settings.KnickpointShare * totalDrop;
            int wanted = Mathf.RoundToInt(share / Mathf.Max(0.1f, Mid(settings.KnickpointDrop)));
            if (wanted <= 0 || share < settings.FallDrop) return knickpoints;

            float length = stations[stations.Length - 1];
            float first = settings.LevelEnds.x + KnickpointMargin;
            float last = length - settings.LevelEnds.y - KnickpointMargin;
            var candidates = new List<(float score, float station)>();
            for (int index = 0; index < stations.Length; index++)
            {
                if (stations[index] < first || stations[index] > last) continue;
                float jitter = 1f + KnickpointJitter * (float)random.NextDouble();
                candidates.Add((valley[index] * jitter, stations[index]));
            }
            candidates.Sort((a, b) => b.score.CompareTo(a.score));
            foreach ((float _, float station) in candidates)
            {
                if (knickpoints.Count >= wanted) break;
                bool free = true;
                foreach (Knickpoint other in knickpoints)
                {
                    if (Mathf.Abs(other.Station - station) < settings.KnickpointSpacing) free = false;
                }
                if (!free) continue;
                knickpoints.Add(new Knickpoint
                {
                    Station = station,
                    Drop = Range(random, settings.KnickpointDrop),
                    Rapid = random.NextDouble() < settings.RapidShare,
                    Length = Range(random, settings.RapidLength)
                });
            }
            knickpoints.Sort((a, b) => a.Station.CompareTo(b.Station));

            // Scale the drops to the share, within the highest drop.
            float sum = SumDrop(knickpoints);
            for (int index = 0; index < knickpoints.Count; index++)
            {
                Knickpoint knickpoint = knickpoints[index];
                knickpoint.Drop = Mathf.Min(settings.MaximumDrop, knickpoint.Drop * share / Mathf.Max(sum, 1e-3f));
                knickpoints[index] = knickpoint;
            }
            return knickpoints;
        }

        private static float SumDrop(List<Knickpoint> knickpoints)
        {
            float sum = 0f;
            foreach (Knickpoint knickpoint in knickpoints)
            {
                sum += knickpoint.Drop;
            }
            return sum;
        }

        // The planned drop at each station with the knickpoint drops added at their stations.
        private static float[] AddKnickpoints(float[] stations, float[] spread, List<Knickpoint> knickpoints)
        {
            var target = (float[])spread.Clone();
            foreach (Knickpoint knickpoint in knickpoints)
            {
                for (int index = 0; index < stations.Length; index++)
                {
                    if (stations[index] >= knickpoint.Station) target[index] += knickpoint.Drop;
                }
            }
            return target;
        }

        // The planned drop from the start to each station without the knickpoints. The valley weights set where the
        // river falls, and a slow random change makes the slope differ between reaches. The level ends get no drop.
        private static float[] SpreadDrop(float[] stations, float[] valley, float totalDrop, RiverProfileSettings settings)
        {
            int count = stations.Length;
            float length = stations[count - 1];
            var weight = (float[])valley.Clone();

            float variationLength = Mathf.Max(10f, settings.VariationLength);
            float offset = settings.Seed * 17.31f;
            for (int index = 0; index < count; index++)
            {
                float noise = Mathf.PerlinNoise(stations[index] / variationLength + offset, 0.5f) * 2f - 1f;
                weight[index] = Mathf.Max(MinimumWeight, weight[index] * (1f + settings.SlopeVariation * noise));
                float station = stations[index];
                if (station < settings.LevelEnds.x || station > length - settings.LevelEnds.y) weight[index] = 0f;
            }

            var drop = new float[count];
            float sum = 0f;
            for (int index = 1; index < count; index++)
            {
                sum += 0.5f * (weight[index] + weight[index - 1]) * (stations[index] - stations[index - 1]);
                drop[index] = sum;
            }
            float scale = sum > 0f ? totalDrop / sum : 0f;
            for (int index = 0; index < count; index++)
            {
                drop[index] *= scale;
            }
            return drop;
        }

        // Splits the river into level pools and drops. Each pool and the drop after it take the planned drop of
        // their length, so the reaches add up to the total drop. The spread drop without the knickpoints sets the
        // channel type. A knickpoint ends the pool before it.
        private void BuildReaches(float[] target, float[] spread, List<Knickpoint> knickpoints,
            RiverProfileSettings settings, System.Random random)
        {
            int nextKnickpoint = 0;
            float length = Stations[Stations.Length - 1];
            float end = Mathf.Max(0f, length - settings.LevelEnds.y);
            float position = Mathf.Min(settings.LevelEnds.x, end);
            float poolWidth = Mid(settings.PoolWidth);
            float chuteWidth = Mid(settings.ChuteWidth);
            float dropped = 0f;
            _reaches.Add(new Reach { Kind = RiverReach.Pool, Start = 0f, End = position });

            while (position < end - 1e-3f)
            {
                float slope = (Sample(spread, Mathf.Min(position + SlopeWindow, length)) - Sample(spread, position)) /
                              Mathf.Max(1f, Mathf.Min(SlopeWindow, length - position));
                RiverReach kind;
                float pool;
                float drop;
                if (slope < settings.RiffleSlope)
                {
                    kind = RiverReach.Riffle;
                    pool = Range(random, RifflePoolLength) * poolWidth;
                    drop = Range(random, RiffleLength) * chuteWidth;
                }
                else if (slope < settings.CascadeSlope)
                {
                    kind = RiverReach.Step;
                    pool = Range(random, StepPoolLength) * poolWidth;
                    drop = Range(random, StepLength);
                }
                else
                {
                    kind = RiverReach.Cascade;
                    pool = Range(random, CascadePoolLength) * poolWidth;
                    drop = Range(random, CascadeLength);
                }

                // A reach that would drop more than the highest step gets a shorter pool.
                float unit = Mathf.Max(1f, pool + drop);
                float unitDrop = Sample(spread, Mathf.Min(position + unit, end)) - Sample(spread, position);
                if (unitDrop > settings.MaximumDrop && unitDrop > 0f)
                {
                    pool = Mathf.Max(MinimumPool, pool * settings.MaximumDrop / unitDrop);
                    unit = Mathf.Max(1f, pool + drop);
                }

                // A knickpoint in this reach ends the pool. Its drop starts at the knickpoint.
                bool atKnickpoint = nextKnickpoint < knickpoints.Count &&
                                    knickpoints[nextKnickpoint].Station < position + unit;
                if (atKnickpoint)
                {
                    Knickpoint knickpoint = knickpoints[nextKnickpoint];
                    nextKnickpoint++;
                    kind = knickpoint.Rapid ? RiverReach.Cascade : RiverReach.Step;
                    drop = knickpoint.Rapid ? knickpoint.Length : Range(random, StepLength);
                    unit = Mathf.Max(knickpoint.Station - position, 0.5f * MinimumPool) + drop;
                }

                // The last reach ends at the level end. A short remainder joins the last pool.
                float unitEnd = position + unit;
                if (end - unitEnd < MinimumPool) unitEnd = end;
                float dropStart = Mathf.Max(position + Mathf.Min(MinimumPool, unitEnd - position) * 0.5f,
                    unitEnd - drop);
                // The last drop takes all the remaining drop, so the river ends exactly at the end level.
                float total = (unitEnd >= end ? target[target.Length - 1] : Sample(target, unitEnd)) - dropped;
                if (kind == RiverReach.Step && total >= settings.FallDrop) kind = RiverReach.Fall;

                _reaches.Add(new Reach { Kind = RiverReach.Pool, Start = position, End = dropStart });
                _reaches.Add(new Reach { Kind = kind, Start = dropStart, End = unitEnd, Drop = total });
                dropped += total;
                position = unitEnd;
            }
            _reaches.Add(new Reach { Kind = RiverReach.Pool, Start = position, End = length });
        }

        // Sets the level, the width, the depth and the bank height at each station from the reaches.
        private void FillStations(float startLevel, RiverProfileSettings settings, System.Random random)
        {
            int count = Stations.Length;
            Level = new float[count];
            HalfWidth = new float[count];
            Depth = new float[count];
            Bank = new float[count];
            Kind = new RiverReach[count];

            // Random values of each reach, drawn in reach order so one seed always gives the same river.
            int reachCount = _reaches.Count;
            var reachWidth = new float[reachCount];
            var reachDepth = new float[reachCount];
            var reachBank = new float[reachCount];
            var reachLevel = new float[reachCount + 1];
            reachLevel[0] = startLevel;
            for (int reach = 0; reach < reachCount; reach++)
            {
                Reach item = _reaches[reach];
                bool pool = item.Kind == RiverReach.Pool;
                reachWidth[reach] = 0.5f * Range(random, pool ? settings.PoolWidth : settings.ChuteWidth);
                reachDepth[reach] = Range(random, pool ? settings.PoolDepth : settings.RunDepth);
                // Steep reaches have higher, rockier banks than gentle ones.
                float steep = item.Kind switch
                {
                    RiverReach.Riffle => 0.1f,
                    RiverReach.Step => 0.6f,
                    RiverReach.Fall => 0.9f,
                    RiverReach.Cascade => 1f,
                    _ => 0.4f
                };
                float bank = Mathf.Lerp(settings.BankHeight.x, settings.BankHeight.y, steep);
                reachBank[reach] = bank * (float)(0.8 + 0.4 * random.NextDouble());
                reachLevel[reach + 1] = reachLevel[reach] - item.Drop;
            }

            int current = 0;
            for (int index = 0; index < count; index++)
            {
                float station = Stations[index];
                while (current < reachCount - 1 && station > _reaches[current].End) current++;
                Reach reach = _reaches[current];
                float span = Mathf.Max(1e-3f, reach.End - reach.Start);
                float along = Mathf.Clamp01((station - reach.Start) / span);
                Kind[index] = reach.Kind;
                if (reach.Kind == RiverReach.Pool)
                {
                    Level[index] = reachLevel[current];
                    // The pool is deepest a short way below the step above it and shallow at its tail.
                    float deep = along < PlungePosition
                        ? Mathf.SmoothStep(0f, 1f, along / PlungePosition)
                        : Mathf.SmoothStep(1f, 0f, (along - PlungePosition) / (1f - PlungePosition));
                    float tail = settings.RunDepth.x;
                    Depth[index] = Mathf.Lerp(tail, reachDepth[current], deep);
                    HalfWidth[index] = PoolHalfWidth(current, station, reachWidth);
                }
                else
                {
                    // Steps and falls drop fast after a level lip. Riffles and cascades slope evenly.
                    float shape = reach.Kind == RiverReach.Step || reach.Kind == RiverReach.Fall
                        ? Mathf.SmoothStep(0f, 1f, along)
                        : along;
                    Level[index] = reachLevel[current] - reach.Drop * shape;
                    Depth[index] = reach.Kind == RiverReach.Step || reach.Kind == RiverReach.Fall
                        ? LipDepth
                        : reachDepth[current];
                    HalfWidth[index] = reachWidth[current];
                }
                Bank[index] = reachBank[current];
            }

            // Banks and depths change over a short distance, not at a sharp line.
            HalfWidth = Smooth(Stations, HalfWidth, WidthSmoothing);
            Bank = Smooth(Stations, Bank, 2f * Mid(settings.PoolWidth));
            Depth = Smooth(Stations, Depth, 3f);
        }

        // A pool narrows at its ends to the width of the drops next to it, so the narrow chute of a short step also
        // covers the pool tail above it and the outflow below it.
        private float PoolHalfWidth(int reach, float station, float[] reachWidth)
        {
            Reach pool = _reaches[reach];
            float width = reachWidth[reach];
            float taper = Mathf.Min(PoolTaper, 0.35f * (pool.End - pool.Start));
            if (taper <= 1e-3f) return width;

            if (reach > 0)
            {
                float fromStart = (station - pool.Start) / taper;
                if (fromStart < 1f) width = Mathf.Lerp(reachWidth[reach - 1], width, Mathf.SmoothStep(0f, 1f, fromStart));
            }
            if (reach < _reaches.Count - 1)
            {
                float fromEnd = (pool.End - station) / taper;
                if (fromEnd < 1f)
                {
                    float narrow = Mathf.Lerp(reachWidth[reach + 1], reachWidth[reach], Mathf.SmoothStep(0f, 1f, fromEnd));
                    width = Mathf.Min(width, narrow);
                }
            }
            return width;
        }

        /// <summary>Linear value of a station array at a distance along the centre line.</summary>
        public float SampleLevel(float station)
        {
            return Interpolate(Stations, Level, station);
        }

        private float Sample(float[] values, float station)
        {
            return Interpolate(Stations, values, station);
        }

        private static float Interpolate(float[] stations, float[] values, float station)
        {
            int count = stations.Length;
            if (count == 0) return 0f;
            if (station <= stations[0]) return values[0];
            if (station >= stations[count - 1]) return values[count - 1];
            int index = Array.BinarySearch(stations, station);
            if (index >= 0) return values[index];
            index = ~index;
            float span = stations[index] - stations[index - 1];
            float t = span > 0f ? (station - stations[index - 1]) / span : 0f;
            return Mathf.Lerp(values[index - 1], values[index], t);
        }

        // Moving average over a distance, with a running sum, so long rivers stay fast.
        private static float[] Smooth(float[] stations, float[] values, float distance)
        {
            int count = values.Length;
            var result = new float[count];
            float half = 0.5f * distance;
            int low = 0;
            int high = 0;
            double sum = 0;
            for (int index = 0; index < count; index++)
            {
                while (high < count && stations[high] <= stations[index] + half)
                {
                    sum += values[high];
                    high++;
                }
                while (stations[low] < stations[index] - half)
                {
                    sum -= values[low];
                    low++;
                }
                result[index] = (float)(sum / Mathf.Max(1, high - low));
            }
            return result;
        }

        private static float Range(System.Random random, Vector2 range)
        {
            return Mathf.Lerp(range.x, range.y, (float)random.NextDouble());
        }

        private static float Mid(Vector2 range)
        {
            return 0.5f * (range.x + range.y);
        }
    }
}
