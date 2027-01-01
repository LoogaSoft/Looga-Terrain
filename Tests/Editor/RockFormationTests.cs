using System.Collections;
using System.Collections.Generic;
using System.IO;
using LoogaSoft.Terrain.Geology;
using LoogaSoft.VirtualGeometry;
using NUnit.Framework;
using Unity.Mathematics;
using UnityEditor;
using UnityEngine;
using UnityEngine.Splines;
using UnityEngine.TestTools;

namespace LoogaSoft.Terrain.Tests
{
    /// <summary>A small block formation on a flat terrain that changes below it and far from it.</summary>
    public sealed class RockFormationTests
    {
        private const int Resolution = 257;
        private const float Size = 256f;
        private const int FarTexel = 20;
        private const int NearTexel = 128;
        private const double Timeout = 30.0;

        private TerrainData _data;
        private GameObject _terrain;
        private GameObject _rock;
        private LoogaRockFormation _formation;
        private bool _virtualGeometry;

        [SetUp]
        public void SetUp()
        {
            _virtualGeometry = LoogaGeneratedVirtualGeometry.Enabled;
            LoogaGeneratedVirtualGeometry.Enabled = false;
            _data = new TerrainData { heightmapResolution = Resolution, size = new Vector3(Size, 50f, Size) };
            _terrain = UnityEngine.Terrain.CreateTerrainGameObject(_data);
            _rock = new GameObject("Rock formation test");
            _rock.SetActive(false);
            var spline = _rock.AddComponent<SplineContainer>();
            spline.Spline = new Spline(new[]
            {
                new float3(120f, 0f, 120f), new float3(136f, 0f, 120f), new float3(136f, 0f, 136f), new float3(120f, 0f, 136f)
            }, TangentMode.Linear, true);
            _formation = _rock.AddComponent<LoogaRockFormation>();
            _formation.SetSpline(spline);
            _formation.SetMode(RockFormationMode.Blocks);
            DeleteCacheFile();
        }

        [TearDown]
        public void TearDown()
        {
            GeneratedMeshCache.WaitForWrites();
            DeleteCacheFile();
            Object.DestroyImmediate(_rock);
            Object.DestroyImmediate(_terrain);
            Object.DestroyImmediate(_data);
            LoogaGeneratedVirtualGeometry.Enabled = _virtualGeometry;
        }

        [UnityTest]
        public IEnumerator BuildsAgainOnlyWhenItsGroundChanges()
        {
            _rock.SetActive(true);
            Assert.AreEqual(0, _formation.ChunkCount, "The load built the rock at once.");
            yield return WaitUntilIdle();
            Bounds first = _formation.GeneratedBounds;
            Mesh mesh = FirstMesh();

            Raise(FarTexel);
            yield return WaitUntilIdle();
            Assert.AreSame(mesh, FirstMesh(), "A far height change built the rock again.");

            Raise(NearTexel);
            yield return WaitUntilIdle();
            Assert.AreNotSame(mesh, FirstMesh(), "A height change below the rock did not build it again.");
            Assert.Greater(_formation.GeneratedBounds.max.y, first.max.y + 1f);
        }

        [UnityTest]
        public IEnumerator LoadsTheLastRockAndThenFollowsTheGround()
        {
            _rock.SetActive(true);
            yield return WaitUntilIdle();
            Bounds first = _formation.GeneratedBounds;
            GeneratedMeshCache.WaitForWrites();

            _rock.SetActive(false);
            Raise(NearTexel);
            _rock.SetActive(true);
            Assert.Greater(_formation.ChunkCount, 0, "The load did not take the last rock.");
            Assert.AreEqual(first.max.y, _formation.GeneratedBounds.max.y, 0.001f);
            yield return WaitUntilIdle();
            Assert.Greater(_formation.GeneratedBounds.max.y, first.max.y + 1f);
        }

        [UnityTest]
        public IEnumerator VirtualGeometryBuildsBehindTheMeshes()
        {
            if (!RockFaceVirtualGeometry.CanBuild) Assert.Ignore(RockFaceVirtualGeometry.CannotBuildMessage);
            _rock.SetActive(true);
            yield return WaitUntilIdle();
            // The finest level keeps no CPU copy, so the builds read the level of the collider.
            var readable = new List<MeshRenderer>();
            _formation.GetGeneratedRenderers(1, readable);
            var sources = new Mesh[readable.Count];
            for (int index = 0; index < sources.Length; index++)
            {
                sources[index] = readable[index].GetComponent<MeshFilter>().sharedMesh;
            }

            const int count = 4;
            var results = new RockFaceVirtualGeometry.Entry[count][];
            for (int build = 0; build < count; build++)
            {
                int slot = build;
                RockFaceVirtualBuild.Add(sources, entries => results[slot] = entries);
            }
            bool canceled = true;
            RockFaceVirtualBuild.Add(sources, _ => canceled = false).Cancel();
            Assert.AreEqual(1, LiveWork.CountPending(LiveWork.VirtualGeometry));
            yield return WaitUntilIdle();

            Assert.IsTrue(canceled);
            for (int chunk = 0; chunk < sources.Length; chunk++)
            {
                VgMeshData expected = RockFaceVirtualGeometry.Build(sources[chunk]).Data;
                foreach (RockFaceVirtualGeometry.Entry[] entries in results)
                {
                    // The cluster spheres can differ in the last bits while Burst still compiles.
                    VgMeshData built = entries[chunk].Data;
                    Assert.AreEqual(expected.Clusters.Length, built.Clusters.Length);
                    CollectionAssert.AreEqual(expected.Positions, built.Positions);
                    CollectionAssert.AreEqual(expected.Attributes, built.Attributes);
                    CollectionAssert.AreEqual(expected.Triangles, built.Triangles);
                }
            }
        }

        [UnityTest]
        public IEnumerator VirtualGeometryOfOtherGroundIsNotUsed()
        {
            if (!RockFaceVirtualGeometry.CanBuild) Assert.Ignore(RockFaceVirtualGeometry.CannotBuildMessage);
            string path = GeneratedMeshCache.PathOf(_formation);
            _rock.SetActive(true);
            yield return WaitUntilIdle();
            GeneratedMeshCache.WaitForWrites();
            Assert.IsTrue(RockFaceVirtualGeometry.EnsureFile(path));
            GeneratedMeshCache.WaitForWrites();
            Assert.IsNotNull(RockFaceVirtualGeometry.Read(path, null, _formation.ChunkCount));

            Raise(NearTexel);
            yield return WaitUntilIdle();
            GeneratedMeshCache.WaitForWrites();
            Assert.IsNull(RockFaceVirtualGeometry.Read(path, null, _formation.ChunkCount));
        }

        [Test]
        public void CacheKeyReadsOnlyTheGroundOfTheRegion()
        {
            var region = new Rect(108f, 108f, 40f, 40f);
            Hash128 first = GeneratedMeshCache.Key(_formation, region, default);
            Raise(FarTexel);
            Assert.AreEqual(first, GeneratedMeshCache.Key(_formation, region, default));
            Raise(NearTexel);
            Assert.AreNotEqual(first, GeneratedMeshCache.Key(_formation, region, default));
        }

        private void DeleteCacheFile()
        {
            string path = GeneratedMeshCache.PathOf(_formation);
            if (File.Exists(path)) File.Delete(path);
            string geometry = RockFaceVirtualGeometry.FilePath(path);
            if (File.Exists(geometry)) File.Delete(geometry);
        }

        // Raises 60 by 60 texels around a texel and reports them, as the stamps do.
        private void Raise(int center)
        {
            const int half = 30;
            int start = Mathf.Max(0, center - half);
            int count = center + half - start;
            var heights = new float[count, count];
            for (int row = 0; row < count; row++)
            {
                for (int column = 0; column < count; column++)
                {
                    heights[row, column] = 0.2f;
                }
            }
            _data.SetHeights(start, start, heights);
            TerrainBaseHeights.RaiseChanged(new Rect(start, start, count, count));
        }

        private Mesh FirstMesh() => Renderers()[0].GetComponent<MeshFilter>().sharedMesh;

        private List<MeshRenderer> Renderers()
        {
            var renderers = new List<MeshRenderer>();
            _formation.GetGeneratedRenderers(0, renderers);
            return renderers;
        }

        private IEnumerator WaitUntilIdle()
        {
            double end = EditorApplication.timeSinceStartup + Timeout;
            while (((ILiveWork)_formation).HasPendingWork || LiveWork.CountPending(LiveWork.VirtualGeometry) > 0)
            {
                Assert.Less(EditorApplication.timeSinceStartup, end, "The rock did not become idle.");
                yield return null;
            }
            Assert.Greater(_formation.ChunkCount, 0);
        }
    }
}
