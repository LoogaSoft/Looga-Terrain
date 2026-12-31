using System.Collections.Generic;
using LoogaSoft.Terrain.Geology;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;

namespace LoogaSoft.Terrain.Tests
{
    /// <summary>Lines a mined tunnel with round rocks. No terrain is in the test, so the ground sets no limit.</summary>
    public sealed class CaveRockLiningTests
    {
        private const float Length = 40f;
        private const float Width = 8f;
        private const float Height = 6f;

        private readonly CaveRockLining _settings = new()
        {
            BlockScale = new Vector2(7f, 9f), FillScale = new Vector2(4f, 5f), MaximumRocks = 400
        };
        private GameObject _rock;

        [SetUp]
        public void SetUp()
        {
            _rock = GameObject.CreatePrimitive(PrimitiveType.Sphere);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_rock);
        }

        [Test]
        public void RocksCoverTheTunnelAndLeaveItFree()
        {
            List<CliffWallKitBuilder.Placement> rocks = Build(Tunnel(2.5f), out float coverage);
            Assert.Greater(rocks.Count, 10);
            Assert.Greater(coverage, 0.8f);
            foreach (CliffWallKitBuilder.Placement rock in rocks)
            {
                // Each rock is a sphere outside the box of the tunnel.
                var half = new float3(Width, Height, Length) * 0.5f;
                float3 position = rock.Position;
                float distance = math.length(math.max(math.abs(position - new float3(0f, half.yz)) - half, 0f));
                Assert.Greater(distance, rock.Scale * 0.5f - 0.5f, $"A rock at {position} is in the tunnel.");
            }
        }

        [Test]
        public void SameInputGivesTheSameRocks()
        {
            List<CliffWallKitBuilder.Placement> first = Build(Tunnel(2.5f), out float firstCoverage);
            List<CliffWallKitBuilder.Placement> second = Build(Tunnel(2.5f), out float secondCoverage);
            Assert.AreEqual(firstCoverage, secondCoverage);
            Assert.AreEqual(first.Count, second.Count);
            for (int index = 0; index < first.Count; index++)
            {
                Assert.IsTrue(first[index].Position.Equals(second[index].Position));
                Assert.IsTrue(first[index].Rotation.Equals(second[index].Rotation));
                Assert.AreEqual(first[index].Scale, second[index].Scale);
            }
        }

        [Test]
        public void TunnelWithoutLiningGetsNoRocks()
        {
            Assert.IsEmpty(Build(Tunnel(0f), out float coverage));
            Assert.AreEqual(0f, coverage);
        }

        private List<CliffWallKitBuilder.Placement> Build(CaveSegment[] cave, out float coverage)
        {
            var rocks = new List<CliffWallKitBuilder.Placement>();
            using var terrain = new TerrainHeightSampler(new Rect(-1e6f, -1e6f, 1f, 1f));
            coverage = CaveRockLiningBuilder.Build(cave, 6f, _settings,
                CliffWallKitPiece.Read(new List<GameObject> { _rock }), terrain, rocks);
            return rocks;
        }

        private static CaveSegment[] Tunnel(float lining)
        {
            var segment = new CaveSegment
            {
                Start = float3.zero, End = new float3(0f, 0f, Length), StartSize = new float2(Width, Height),
                EndSize = new float2(Width, Height), CornerRadius = 0.5f, Shape = CaveShape.Cut, Lining = lining,
                StartPlane = new float2(0f, 1f), EndPlane = new float2(0f, 1f),
                BoundsMin = new float3(-12f, -8f, -8f), BoundsMax = new float3(12f, 14f, Length + 8f)
            };
            return new[] { segment };
        }
    }
}
