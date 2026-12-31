using NUnit.Framework;
using UnityEditor;
using Unity.Mathematics;
using UnityEngine;
using UnityEngine.Splines;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    public sealed class StampUpgradeTests
    {
        // A tile of 1 km with a height of 2 km.
        private static readonly StampUpgrade Upgrade = new StampUpgrade(1000f, 4000f);

        private GameObject _root;

        [TearDown]
        public void TearDown()
        {
            if (_root) Object.DestroyImmediate(_root);
        }

        [TestCase(30f, 63.8f)]
        [TestCase(32f, 65.5f)]
        [TestCase(38f, 69.9f)]
        [TestCase(48f, 75.4f)]
        [TestCase(0f, 0f)]
        [TestCase(-5f, -5f)]
        public void OldLimitGivesTheTrueAngle(float reading, float angle)
        {
            Assert.That(Upgrade.ToAngle(reading), Is.EqualTo(angle).Within(0.25f));
        }

        [Test]
        public void AngleAndReadingAreInverse()
        {
            for (float angle = 1f; angle < 89.5f; angle += 1.5f)
            {
                Assert.That(Upgrade.ToAngle(Upgrade.ToReading(angle)), Is.EqualTo(angle).Within(0.05f));
            }
        }

        [Test]
        public void LimitAboveAllReadingsStillTakesVerticalGround()
        {
            Assert.That(Upgrade.ToAngle(142f), Is.GreaterThan(90f));
        }

        // The weight of the converted filter on the true angle is the weight of the old filter on its reading.
        [Test]
        public void ConvertedFilterKeepsTheEdges()
        {
            var filter = new StampRangeFilter();
            filter.Set(true, new Vector2(21.85f, 38f), new Vector2(3f, 12.6f), 0.7f);
            Upgrade.Convert(filter);
            Assert.That(Upgrade.ToReading(filter.Range.x), Is.EqualTo(21.85f).Within(0.05f));
            Assert.That(Upgrade.ToReading(filter.Range.y), Is.EqualTo(38f).Within(0.05f));
            Assert.That(Upgrade.ToReading(filter.Range.x - filter.Smoothness.x), Is.EqualTo(18.85f).Within(0.05f));
            Assert.That(Upgrade.ToReading(filter.Range.y + filter.Smoothness.y), Is.EqualTo(50.6f).Within(0.05f));
            Assert.That(filter.Weight, Is.EqualTo(0.7f));
            Assert.That(filter.Enabled, Is.True);
        }

        [Test]
        public void OldStampsConvertOneTime()
        {
            LoogaStampWorld world = CreateWorld();
            LoogaObjectStamp old = AddStamp(world);
            SetData(old, 0, 0);
            LoogaObjectStamp steepness = AddStamp(world);
            SetData(steepness, 0, 1);
            LoogaObjectStamp current = AddStamp(world);

            world.UpgradeStampData();
            world.UpgradeStampData();
            Assert.That(old.SlopeFilter.Range.y, Is.EqualTo(Upgrade.ToAngle(30f)).Within(0.01f), "MicroVerse value");
            Assert.That(steepness.SlopeFilter.Range.y, Is.EqualTo(30f), "Already a true angle");
            Assert.That(current.SlopeFilter.Range.y, Is.EqualTo(30f), "New stamp");
            Assert.That(old.UpgradeData(Upgrade), Is.False, "Second conversion");
            Assert.That(steepness.Prototypes[0].SlopeAlignment, Is.EqualTo(0.43f).Within(0.01f));
            Assert.That(current.Prototypes[0].SlopeAlignment, Is.EqualTo(1f));
        }

        // Old path clears had a tree clear and an object clear. Both removed objects.
        [TestCase(true, 5f, 4f)]
        [TestCase(false, 3f, 4f)]
        public void TreeClearJoinsTheObjectClear(bool objects, float width, float smoothness)
        {
            LoogaStampWorld world = CreateWorld();
            var pathObject = new GameObject("Path");
            pathObject.transform.SetParent(world.transform, false);
            pathObject.AddComponent<LoogaSplinePath>();
            var clear = pathObject.AddComponent<LoogaPathClear>();
            var serialized = new SerializedObject(clear);
            serialized.FindProperty("_dataVersion").intValue = 0;
            SetShape(serialized.FindProperty("_objects"), objects, 5f, 2f);
            SetShape(serialized.FindProperty("_trees"), true, 3f, 4f);
            serialized.ApplyModifiedPropertiesWithoutUndo();

            world.UpgradeStampData();
            Assert.That(clear.Objects.Enabled, Is.True);
            Assert.That(clear.Objects.Width, Is.EqualTo(width));
            Assert.That(clear.Objects.Smoothness, Is.EqualTo(smoothness));
        }

        // Old fields stopped at 316 m, so a larger distance had no effect.
        [TestCase(1300f, 158.11f)]
        [TestCase(128f, 128f)]
        public void AreaDistanceKeepsItsRealReach(float distance, float expected)
        {
            LoogaStampWorld world = CreateWorld();
            var area = new GameObject("Area").AddComponent<LoogaSplineArea>();
            area.transform.SetParent(world.transform, false);
            area.Set(null, 256, distance, false);
            var serialized = new SerializedObject(area);
            Assert.That(serialized.FindProperty("_dataVersion").intValue, Is.EqualTo(1), "New area");
            serialized.FindProperty("_dataVersion").intValue = 0;
            serialized.ApplyModifiedPropertiesWithoutUndo();

            world.UpgradeStampData();
            Assert.That(area.MaxDistance, Is.EqualTo(expected).Within(0.01f));
            area.Set(null, 256, 1300f, false);
            Assert.That(area.UpgradeData(), Is.False, "Second conversion");
            Assert.That(area.MaxDistance, Is.EqualTo(1300f));
        }

        // The rectangle has all splines of a turned and scaled container, with the full reach on each side.
        [Test]
        public void AreaRectangleHoldsAllSplines()
        {
            LoogaStampWorld world = CreateWorld();
            var container = new GameObject("Spline").AddComponent<SplineContainer>();
            container.transform.SetParent(world.transform, false);
            container.transform.SetPositionAndRotation(new Vector3(100f, 0f, 200f), Quaternion.Euler(0f, 90f, 0f));
            container.transform.localScale = new Vector3(2f, 1f, 2f);
            container.Spline = new Spline(new[] { new BezierKnot(new float3(0f, 0f, 0f)), new BezierKnot(new float3(0f, 0f, 10f)) });
            container.AddSpline(new Spline(new[] { new BezierKnot(new float3(5f, 0f, 0f)), new BezierKnot(new float3(5f, 0f, 30f)) }));
            var area = new GameObject("Area").AddComponent<LoogaSplineArea>();
            area.transform.SetParent(world.transform, false);
            area.Set(container, 256, 8f, false);
            Rect rect = area.GetCullRect();
            Assert.That(rect.xMin, Is.EqualTo(84f).Within(0.01f));
            Assert.That(rect.xMax, Is.EqualTo(176f).Within(0.01f));
            Assert.That(rect.yMin, Is.EqualTo(174f).Within(0.01f));
            Assert.That(rect.yMax, Is.EqualTo(216f).Within(0.01f));
        }

        private LoogaStampWorld CreateWorld()
        {
            _root = new GameObject("Stamp World");
            return _root.AddComponent<LoogaStampWorld>();
        }

        private static LoogaObjectStamp AddStamp(LoogaStampWorld world)
        {
            var stamp = new GameObject("Stamp").AddComponent<LoogaObjectStamp>();
            stamp.transform.SetParent(world.transform, false);
            stamp.SlopeFilter.Set(true, new Vector2(0f, 30f), Vector2.zero, 1f);
            var prototype = new ObjectPrototype(null);
            prototype.SetRotation(Vector2.zero, Vector2.zero, Vector2.zero, AxisLock.None, 1f);
            stamp.SetPrototypes(new[] { prototype });
            return stamp;
        }

        private static void SetData(Component stamp, int version, int slopeMeasure)
        {
            var serialized = new SerializedObject(stamp);
            serialized.FindProperty("_dataVersion").intValue = version;
            serialized.FindProperty("_slopeMeasure").intValue = slopeMeasure;
            serialized.ApplyModifiedPropertiesWithoutUndo();
        }

        private static void SetShape(SerializedProperty shape, bool enabled, float width, float smoothness)
        {
            shape.FindPropertyRelative("_enabled").boolValue = enabled;
            shape.FindPropertyRelative("_width").floatValue = width;
            shape.FindPropertyRelative("_smoothness").floatValue = smoothness;
        }
    }
}
