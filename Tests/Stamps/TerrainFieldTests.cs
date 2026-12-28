using NUnit.Framework;
using UnityEngine;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    public sealed class TerrainFieldTests
    {
        private const int Size = 128;
        private const float TileHeight = 100f;

        private TerrainData _data;
        private GameObject _tile;
        private TerrainFieldMaps _maps;

        [SetUp]
        public void SetUp()
        {
            if (!SystemInfo.supportsComputeShaders)
            {
                Assert.Ignore("Terrain fields require compute shaders.");
            }
            _data = new TerrainData { heightmapResolution = Size + 1 };
            _data.size = new Vector3(Size, TileHeight, Size);
            _tile = UnityEngine.Terrain.CreateTerrainGameObject(_data);
            _maps = new TerrainFieldMaps();
        }

        [TearDown]
        public void TearDown()
        {
            _maps?.Dispose();
            Object.DestroyImmediate(_tile);
            Object.DestroyImmediate(_data);
        }

        // Two banks of 60 degrees: the relief shows their height, and the steepness is the same.
        [TestCase(4f)]
        [TestCase(12f)]
        public void ReliefIsTheHeightOfABank(float bankHeight)
        {
            const int Middle = Size / 2;
            float slope = Mathf.Tan(60f * Mathf.Deg2Rad);
            var heights = new float[Size + 1, Size + 1];
            for (int z = 0; z <= Size; z++)
            {
                for (int x = 0; x <= Size; x++)
                {
                    heights[z, x] = (20f + Mathf.Clamp((x - Middle) * slope, -bankHeight / 2f, bankHeight / 2f)) / TileHeight;
                }
            }
            _data.SetHeights(0, 0, heights);

            TerrainFieldMaps.TileFields fields = _maps.Get(new StampTile(_tile.GetComponent<UnityEngine.Terrain>()),
                terrain => terrain.terrainData.heightmapTexture);

            Assert.That(Read(fields.Relief, Middle), Is.EqualTo(bankHeight).Within(0.3f));
            Assert.That(Read(fields.Relief, Middle + 30), Is.EqualTo(0f).Within(0.01f));
        }

        private static float Read(RenderTexture map, int x)
        {
            RenderTexture active = RenderTexture.active;
            RenderTexture.active = map;
            var pixel = new Texture2D(1, 1, TextureFormat.RGBAFloat, false, true);
            pixel.ReadPixels(new Rect(x, map.height / 2, 1f, 1f), 0, 0);
            RenderTexture.active = active;
            float value = pixel.GetPixel(0, 0).r;
            Object.DestroyImmediate(pixel);
            return value;
        }
    }
}
