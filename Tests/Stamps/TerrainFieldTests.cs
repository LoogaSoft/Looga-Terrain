using System;
using NUnit.Framework;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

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

        // The flow map that is measured over several ticks is the same as the direct one. A height change drops it.
        [Test]
        public void FlowWithoutWaitEqualsTheDirectFlow()
        {
            var heights = new float[Size + 1, Size + 1];
            for (int z = 0; z <= Size; z++)
            {
                for (int x = 0; x <= Size; x++)
                {
                    heights[z, x] = (20f + z * 0.1f + Mathf.Abs(x - Size / 2) * 0.5f) / TileHeight;
                }
            }
            _data.SetHeights(0, 0, heights);
            var tile = new StampTile(_tile.GetComponent<UnityEngine.Terrain>());
            Func<UnityEngine.Terrain, RenderTexture> source = terrain => terrain.terrainData.heightmapTexture;

            Assert.That(_maps.StartFlow(new[] { tile }, source), Is.False, "Missing map");
            FinishFlow();
            Assert.That(_maps.StartFlow(new[] { tile }, source), Is.True, "Stored map");
            float[] stepped = ReadRow(_maps.Get(tile, source, true).Water);
            _maps.ClearFlow();
            Assert.That(ReadRow(_maps.Get(tile, source, true).Water), Is.EqualTo(stepped));
            Assert.That(Mathf.Max(stepped), Is.GreaterThan(Mathf.Min(stepped) + 0.5f), "Water collects in the valley");

            _maps.ClearFlow();
            _maps.StartFlow(new[] { tile }, source);
            _maps.InvalidateFlow(tile.WorldRect);
            FinishFlow();
            Assert.That(_maps.StartFlow(new[] { tile }, source), Is.False, "A map of the old ground is not stored");
        }

        private void FinishFlow()
        {
            AsyncGPUReadback.WaitAllRequests();
            var timer = System.Diagnostics.Stopwatch.StartNew();
            while (!_maps.StepFlow())
            {
                Assert.That(timer.Elapsed.TotalSeconds, Is.LessThan(10.0), "The flow job ends");
            }
        }

        private static float[] ReadRow(Texture map)
        {
            RenderTexture copy = RenderTexture.GetTemporary(map.width, map.height, 0, RenderTextureFormat.ARGBFloat,
                RenderTextureReadWrite.Linear);
            Graphics.Blit(map, copy);
            var row = new float[map.width];
            for (int x = 0; x < row.Length; x++)
            {
                row[x] = Read(copy, x);
            }
            RenderTexture.ReleaseTemporary(copy);
            return row;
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
