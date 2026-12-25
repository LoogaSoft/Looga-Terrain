using LoogaSoft.Terrain.Water;
using NUnit.Framework;
using UnityEngine;

namespace LoogaSoft.Terrain.Tests
{
    public sealed class RiverProfileTests
    {
        private const float Tolerance = 1e-3f;

        private static float[] Stations(float length)
        {
            int count = Mathf.RoundToInt(length) + 1;
            var stations = new float[count];
            for (int index = 0; index < count; index++)
            {
                stations[index] = index;
            }
            return stations;
        }

        [Test]
        public void LevelsKeepTheEndsAndNeverRise()
        {
            var settings = new RiverProfileSettings();
            RiverProfile profile = RiverProfile.Build(Stations(1500f), 354.5f, 320f, null, settings);

            Assert.AreEqual(354.5f, profile.Level[0], Tolerance);
            Assert.AreEqual(320f, profile.Level[profile.Level.Length - 1], Tolerance);
            for (int index = 1; index < profile.Level.Length; index++)
            {
                Assert.LessOrEqual(profile.Level[index], profile.Level[index - 1] + Tolerance, "station " + index);
            }
        }

        [Test]
        public void LevelEndsStayLevel()
        {
            var settings = new RiverProfileSettings { LevelEnds = new Vector2(20f, 60f) };
            RiverProfile profile = RiverProfile.Build(Stations(1000f), 400f, 380f, null, settings);

            for (int index = 0; index <= 20; index++)
            {
                Assert.AreEqual(400f, profile.Level[index], Tolerance);
            }
            for (int index = 940; index <= 1000; index++)
            {
                Assert.AreEqual(380f, profile.Level[index], Tolerance);
            }
        }

        [Test]
        public void ReachDropsAddUpToTheTotalDrop()
        {
            var settings = new RiverProfileSettings();
            RiverProfile profile = RiverProfile.Build(Stations(1200f), 300f, 260f, null, settings);

            float sum = 0f;
            foreach (RiverProfile.Reach reach in profile.Reaches)
            {
                sum += reach.Drop;
                if (reach.Kind == RiverReach.Pool) Assert.AreEqual(0f, reach.Drop, Tolerance);
            }
            Assert.AreEqual(40f, sum, 0.01f);
        }

        [Test]
        public void TheRiverIsNotOneEvenSlope()
        {
            var settings = new RiverProfileSettings();
            RiverProfile profile = RiverProfile.Build(Stations(1500f), 354.5f, 320f, null, settings);

            int pools = 0;
            int drops = 0;
            foreach (RiverProfile.Reach reach in profile.Reaches)
            {
                if (reach.Kind == RiverReach.Pool) pools++;
                else drops++;
            }
            Assert.Greater(pools, 10);
            Assert.Greater(drops, 10);
        }

        [Test]
        public void WidthsAndDepthsStayInTheirRanges()
        {
            var settings = new RiverProfileSettings();
            RiverProfile profile = RiverProfile.Build(Stations(1500f), 354.5f, 320f, null, settings);

            for (int index = 0; index < profile.Stations.Length; index++)
            {
                Assert.GreaterOrEqual(profile.HalfWidth[index], 0.5f * settings.ChuteWidth.x - Tolerance);
                Assert.LessOrEqual(profile.HalfWidth[index], 0.5f * settings.PoolWidth.y + Tolerance);
                Assert.Greater(profile.Depth[index], 0f);
                Assert.LessOrEqual(profile.Depth[index], settings.PoolDepth.y + Tolerance);
            }
        }

        [Test]
        public void NarrowValleyReachesTakeMoreOfTheDrop()
        {
            float[] stations = Stations(1500f);
            var weights = new float[stations.Length];
            for (int index = 0; index < weights.Length; index++)
            {
                weights[index] = index > 500 && index < 1000 ? 3f : 0.5f;
            }
            var settings = new RiverProfileSettings { ValleyInfluence = 1f, SlopeVariation = 0f };
            RiverProfile profile = RiverProfile.Build(stations, 400f, 360f, weights, settings);

            float middle = profile.SampleLevel(500f) - profile.SampleLevel(1000f);
            float outside = 40f - middle;
            Assert.Greater(middle, 2f * outside);
        }

        [Test]
        public void KnickpointsGiveFallsAndRapids()
        {
            var settings = new RiverProfileSettings();
            RiverProfile profile = RiverProfile.Build(Stations(1500f), 354.5f, 320f, null, settings);

            int knickpoints = 0;
            float highest = 0f;
            foreach (RiverProfile.Reach reach in profile.Reaches)
            {
                if (reach.Kind == RiverReach.Fall || reach.Kind == RiverReach.Cascade) knickpoints++;
                highest = Mathf.Max(highest, reach.Drop);
            }
            Assert.GreaterOrEqual(knickpoints, 2);
            Assert.GreaterOrEqual(highest, settings.KnickpointDrop.x);
            Assert.LessOrEqual(highest, settings.MaximumDrop + 1f);
        }

        [Test]
        public void OneSeedGivesOneRiver()
        {
            var settings = new RiverProfileSettings { Seed = 4 };
            RiverProfile first = RiverProfile.Build(Stations(800f), 200f, 180f, null, settings);
            RiverProfile second = RiverProfile.Build(Stations(800f), 200f, 180f, null, settings);
            RiverProfile other = RiverProfile.Build(Stations(800f), 200f, 180f, null,
                new RiverProfileSettings { Seed = 5 });

            CollectionAssert.AreEqual(first.Level, second.Level);
            CollectionAssert.AreEqual(first.HalfWidth, second.HalfWidth);
            CollectionAssert.AreNotEqual(first.Level, other.Level);
        }
    }
}
