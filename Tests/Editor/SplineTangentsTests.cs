using System.Collections.Generic;
using LoogaSoft.Terrain.Geology;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Tests
{
    public sealed class SplineTangentsTests
    {
        private GameObject _gameObject;
        private SplineContainer _spline;

        [SetUp]
        public void SetUp()
        {
            _gameObject = new GameObject("Spline tangents test");
            _spline = _gameObject.AddComponent<SplineContainer>();
            _spline.Spline = new Spline(new[]
            {
                new BezierKnot(new float3(0f, 0f, 0f)),
                new BezierKnot(new float3(50f, 0f, 0f)),
                new BezierKnot(new float3(100f, 0f, 0f))
            });
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_gameObject);
        }

        [Test]
        public void EscarpmentSamples_KnotsWithoutHandlesKeepTheirDirection()
        {
            List<BasaltSplineSample> samples = BasaltEscarpment.SampleSpline(_spline, 100f, 0f, 1f, 5f);

            foreach (BasaltSplineSample sample in samples) AssertDirection(sample.Tangent, sample.Distance);
        }

        [Test]
        public void KitFaceSamples_KnotsWithoutHandlesKeepTheirDirection()
        {
            const int count = 21;
            LoogaRockKitFace.SampleSpline(_spline, 0f, 5f, 100f, count, out Vector3[] points, out Vector3[] tangents);

            for (int index = 0; index < count; index++) AssertDirection(tangents[index], points[index].x);
        }

        private static void AssertDirection(Vector3 tangent, float distance)
        {
            Assert.That(Vector3.Dot(tangent.normalized, Vector3.right), Is.GreaterThan(0.999f),
                "Sample at " + distance + " m");
        }
    }
}
