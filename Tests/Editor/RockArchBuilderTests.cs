using LoogaSoft.Terrain.Geology;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Tests
{
    public sealed class RockArchBuilderTests
    {
        [Test]
        public void SamplePath_KnotsWithoutHandlesKeepTheirDirection()
        {
            var gameObject = new GameObject("Rock arch path test");
            try
            {
                SplineContainer container = gameObject.AddComponent<SplineContainer>();
                container.Spline = new Spline(new[]
                {
                    new BezierKnot(new float3(0f, 0f, 0f)),
                    new BezierKnot(new float3(0f, 0f, 50f)),
                    new BezierKnot(new float3(0f, 0f, 100f))
                });
                var blocks = new RockArchBlocks();

                RockArchBuilder.ArchPath path = RockArchBuilder.SamplePath(container, blocks);

                for (int index = 0; index < path.Centers.Length; index++)
                {
                    Assert.That(Vector3.Dot(path.Tangents[index], Vector3.forward), Is.GreaterThan(0.999f),
                        "Tangent " + index);
                    Assert.That(path.Sides[index].magnitude, Is.EqualTo(1f).Within(0.001f), "Side " + index);
                    Assert.That(path.Ups[index].magnitude, Is.EqualTo(1f).Within(0.001f), "Up " + index);
                }
                Assert.That(path.Centers[0].z, Is.LessThan(-blocks.FootDepth), "The first foot goes on.");
                Assert.That(path.Centers[^1].z, Is.GreaterThan(100f + blocks.FootDepth), "The last foot goes on.");
            }
            finally
            {
                Object.DestroyImmediate(gameObject);
            }
        }
    }
}
