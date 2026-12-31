using NUnit.Framework;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    public sealed class StampMappingTests
    {
        private const int Resolution = 2049;
        private TerrainData _data;
        private GameObject _terrain;
        private GameObject _stamp;

        [SetUp]
        public void SetUp()
        {
            _data = new TerrainData { heightmapResolution = Resolution, size = new Vector3(1000f, 2000f, 1000f) };
            _terrain = UnityEngine.Terrain.CreateTerrainGameObject(_data);
            _terrain.transform.position = new Vector3(3000f, 0f, -2000f);
            _stamp = new GameObject("Stamp");
            _stamp.transform.SetPositionAndRotation(new Vector3(3250f, 120f, -1250f), Quaternion.Euler(0f, 30f, 0f));
            _stamp.transform.localScale = new Vector3(300f, 50f, 200f);
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_stamp);
            Object.DestroyImmediate(_terrain);
            Object.DestroyImmediate(_data);
        }

        [Test]
        public void SampleReadsTheStampAtItsWorldPosition()
        {
            var tile = new StampTile(_terrain.GetComponent<UnityEngine.Terrain>());
            Matrix4x4 map = StampMapping.TileToStamp(tile, _stamp.transform);
            float spacing = 1000f / (Resolution - 1);
            foreach (Vector2Int sample in new[] { new Vector2Int(0, 2048), new Vector2Int(512, 1536), new Vector2Int(620, 1600) })
            {
                Vector2 expected = StampUv(new Vector2(sample.x * spacing, sample.y * spacing));
                Vector2 actual = Map(map, sample, Resolution);
                Assert.That(actual.x, Is.EqualTo(expected.x).Within(2e-5f));
                Assert.That(actual.y, Is.EqualTo(expected.y).Within(2e-5f));
            }
        }

        // Two tiles of other sizes and resolutions read the same stamp position at a point of their common edge.
        [Test]
        public void TilesReadTheSameStampPositionAtTheirEdge()
        {
            var data = new TerrainData { heightmapResolution = 257, size = new Vector3(4000f, 1000f, 4000f) };
            GameObject other = UnityEngine.Terrain.CreateTerrainGameObject(data);
            try
            {
                other.transform.position = new Vector3(4000f, 0f, -4000f);
                Matrix4x4 a = StampMapping.TileToStamp(new StampTile(_terrain.GetComponent<UnityEngine.Terrain>()),
                    _stamp.transform);
                Matrix4x4 b = StampMapping.TileToStamp(new StampTile(other.GetComponent<UnityEngine.Terrain>()),
                    _stamp.transform);
                // World z -1250 is 0.75 of the first tile and 0.6875 of the second.
                Vector3 fromA = a.MultiplyPoint3x4(new Vector3(1f, 0.75f, 0f));
                Vector3 fromB = b.MultiplyPoint3x4(new Vector3(0f, 0.6875f, 0f));
                Assert.That(Vector3.Distance(fromA, fromB), Is.LessThan(2e-5f));
            }
            finally
            {
                Object.DestroyImmediate(other);
                Object.DestroyImmediate(data);
            }
        }

        [Test]
        public void CullRectHoldsAllCornersOfATurnedStamp()
        {
            _stamp.transform.SetPositionAndRotation(Vector3.zero, Quaternion.Euler(0f, 45f, 0f));
            _stamp.transform.localScale = new Vector3(100f, 10f, 100f);
            Rect rect = StampMapping.CullRect(_stamp.transform);
            float diagonal = 100f * Mathf.Sqrt(0.5f);
            Assert.That(rect.xMax, Is.EqualTo(diagonal).Within(1e-3f));
            Assert.That(rect.yMax, Is.EqualTo(diagonal).Within(1e-3f));
            Assert.That(rect.xMin, Is.EqualTo(-diagonal).Within(1e-3f));
            Assert.That(rect.yMin, Is.EqualTo(-diagonal).Within(1e-3f));
        }

        [Test]
        public void StampTexelsCoverEveryInsideSample()
        {
            const int resolution = 65;
            // A resolution change also changes the terrain size. Set the size again.
            _data.heightmapResolution = resolution;
            _data.size = new Vector3(1000f, 2000f, 1000f);
            var tile = new StampTile(_terrain.GetComponent<UnityEngine.Terrain>());
            Matrix4x4 map = StampMapping.TileToStamp(tile, _stamp.transform);
            RectInt texels = StampMapping.StampTexels(map, resolution);
            int inside = 0;
            for (int z = 0; z < resolution; z++)
            {
                for (int x = 0; x < resolution; x++)
                {
                    Vector2 uv = Map(map, new Vector2Int(x, z), resolution);
                    if (uv.x < 0f || uv.x > 1f || uv.y < 0f || uv.y > 1f) continue;
                    inside++;
                    Assert.That(texels.Contains(new Vector2Int(x, z)), Is.True, "Texel " + x + ", " + z);
                }
            }
            Assert.That(inside, Is.GreaterThan(0));
        }

        // Stamp UV of a point in tile space (metres from the tile corner).
        private Vector2 StampUv(Vector2 tilePoint)
        {
            Transform stamp = _stamp.transform;
            Vector2 offset = tilePoint - new Vector2(stamp.position.x - 3000f, stamp.position.z + 2000f);
            float yaw = stamp.eulerAngles.y * Mathf.Deg2Rad;
            var turned = new Vector2(Mathf.Cos(yaw) * offset.x - Mathf.Sin(yaw) * offset.y,
                Mathf.Sin(yaw) * offset.x + Mathf.Cos(yaw) * offset.y);
            Vector3 size = stamp.lossyScale;
            return new Vector2(0.5f + turned.x / size.x, 0.5f + turned.y / size.z);
        }

        private static Vector2 Map(Matrix4x4 map, Vector2Int sample, int resolution)
        {
            var uv = new Vector2(sample.x / (resolution - 1f), sample.y / (resolution - 1f));
            Vector3 stampUv = map.MultiplyPoint3x4(new Vector3(uv.x, uv.y, 0f));
            return new Vector2(stampUv.x, stampUv.y);
        }
    }
}
