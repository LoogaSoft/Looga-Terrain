using NUnit.Framework;
using Unity.Collections;
using Unity.Mathematics;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // TerrainFlow: the smooth upstream area at the edge of a filled flat, and standing water in a closed basin.
    public sealed class TerrainFlowTests
    {
        private const int Size = 128;
        private const int Apron = 24;
        private const int Inner = Size - 2 * Apron;
        private const float Cell = 2f;

        [Test]
        public void SmoothAreaTurnsThePitEdgeIntoASlope()
        {
            using var heights = new NativeArray<float>(Size * Size, Allocator.TempJob);
            using var output = new NativeArray<ushort>(Inner * Inner * 2, Allocator.TempJob);
            using var smooth = new NativeArray<ushort>(Inner * Inner, Allocator.TempJob);
            NativeArray<float> target = heights;
            // A slope that falls along x, with a wide pit in the middle.
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    bool pit = math.abs(x - 64) < 20 && math.abs(y - 64) < 20;
                    target[y * Size + x] = pit ? 10f : 100f - x * 0.5f;
                }
            }

            TerrainFlow.Run(heights, Size, Apron, Cell, output, smooth);

            int row = 64 - Apron;
            float Area(int x) => math.f16tof32(output[(row * Inner + x - Apron) * 2]);
            float Smooth(int x) => math.f16tof32(smooth[row * Inner + x - Apron]);
            // Far inside the pit both values agree. The upstream edge of the pit jumps, the smooth value does not.
            Assert.That(Smooth(64), Is.EqualTo(Area(64)).Within(0.01f));
            float largestStep = 0f;
            float largestSmoothStep = 0f;
            for (int x = 36; x < 56; x++)
            {
                largestStep = math.max(largestStep, math.abs(Area(x + 1) - Area(x)));
                largestSmoothStep = math.max(largestSmoothStep, math.abs(Smooth(x + 1) - Smooth(x)));
            }
            Assert.That(largestStep, Is.GreaterThan(0.5f));
            Assert.That(largestSmoothStep, Is.LessThan(0.3f * largestStep));
        }

        // A round bowl whose rim spills at 92 m. Water at the given level fills the middle of the bowl.
        private static void Bowl(NativeArray<float> heights, NativeArray<float> levels, float level)
        {
            for (int y = 0; y < Size; y++)
            {
                for (int x = 0; x < Size; x++)
                {
                    float radius = math.length(new float2(x - 64, y - 64));
                    float ground = 10f + 0.02f * radius * radius;
                    heights[y * Size + x] = ground;
                    levels[y * Size + x] = ground < level ? level : float.NaN;
                }
            }
        }

        private static float RunArea(float level, bool water, int x)
        {
            using var heights = new NativeArray<float>(Size * Size, Allocator.TempJob);
            using var levels = new NativeArray<float>(Size * Size, Allocator.TempJob);
            using var output = new NativeArray<ushort>(Inner * Inner * 2, Allocator.TempJob);
            using var smooth = new NativeArray<ushort>(Inner * Inner, Allocator.TempJob);
            Bowl(heights, levels, level);
            TerrainFlow.Run(heights, Size, Apron, Cell, output, smooth, water ? levels : default);
            int row = 64 - Apron;
            return math.f16tof32(output[(row * Inner + x - Apron) * 2]);
        }

        [Test]
        public void WaterBelowTheRimEndsTheFlow()
        {
            // Ground 30 cells from the centre lies above the 20 m water and below the 92 m rim.
            float filled = RunArea(20f, false, 94);
            float drained = RunArea(20f, true, 94);
            // Without the water the whole basin is one filled flat with the area of its outlet.
            Assert.That(filled, Is.GreaterThan(4f));
            // With the water the shore drains into the lake and keeps a small upstream area.
            Assert.That(drained, Is.LessThan(filled - 1.5f));
        }

        [Test]
        public void WaterAtTheRimKeepsTheFlow()
        {
            // Water over the rim height overflows, so the flow is the same as without water.
            Assert.That(RunArea(95f, true, 70), Is.EqualTo(RunArea(95f, false, 70)).Within(1e-3f));
        }
    }
}
