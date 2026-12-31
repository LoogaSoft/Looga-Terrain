using System.Collections.Generic;
using System.Linq;
using LoogaSoft.Terrain.Roads;
using LoogaSoft.Terrain.Roads.Editor;
using NUnit.Framework;
using UnityEditor;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.Rendering;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // A straight road slab along x, cut into chunks of 50 m.
    public sealed class RoadSlabLodTests
    {
        private const string Folder = "Assets/RoadSlabLodTests";
        private const float Spacing = 0.75f;
        private const int Columns = 13;

        private LoogaRoadNetwork _network;
        private Material _material;

        [SetUp]
        public void SetUp()
        {
            EditorSceneManager.NewScene(NewSceneSetup.EmptyScene, NewSceneMode.Single);
            AssetDatabase.DeleteAsset(Folder);
            AssetDatabase.CreateFolder("Assets", "RoadSlabLodTests");
            _network = new GameObject("Roads").AddComponent<LoogaRoadNetwork>();
            _material = new Material(Shader.Find("Hidden/InternalErrorShader"));
        }

        [TearDown]
        public void TearDown()
        {
            Object.DestroyImmediate(_material);
            AssetDatabase.DeleteAsset(Folder);
        }

        [Test]
        public void ChangedChunksOnlyAreBuiltAgainAndMatchAFullBuild()
        {
            Transform slab = CreateSlab("Slab", 600f, 0f);
            Mesh full = slab.GetComponent<MeshFilter>().sharedMesh;
            Assert.IsTrue(LoogaRoadSlabLods.Apply(slab, full, _material, _network));
            Dictionary<string, GameObject> before = Chunks(slab);
            string[] order = slab.Cast<Transform>().Select(chunk => chunk.name).ToArray();
            Assert.AreEqual(12, before.Count);

            Shape(full, 600f, 0.4f);
            LoogaRoadSlabLods.Apply(slab, full, _material, _network);
            Transform fresh = CreateSlab("Fresh", 600f, 0.4f);
            LoogaRoadSlabLods.Apply(fresh, fresh.GetComponent<MeshFilter>().sharedMesh, _material, _network);

            Dictionary<string, GameObject> after = Chunks(slab);
            int kept = after.Count(chunk => before[chunk.Key] == chunk.Value);
            Assert.AreEqual(11, kept, "Only the chunk with the bump changes.");
            CollectionAssert.AreEqual(order, slab.Cast<Transform>().Select(chunk => chunk.name));
            AssertSameChunks(fresh, slab);
        }

        [Test]
        public void SameSlabKeepsItsChunks()
        {
            Transform slab = CreateSlab("Slab", 200f, 0.4f);
            Mesh full = slab.GetComponent<MeshFilter>().sharedMesh;
            LoogaRoadSlabLods.Apply(slab, full, _material, _network);
            Dictionary<string, GameObject> before = Chunks(slab);

            Assert.IsFalse(LoogaRoadSlabLods.Apply(slab, full, _material, _network));

            CollectionAssert.AreEquivalent(before, Chunks(slab));
        }

        [Test]
        public void ShorterSlabLosesItsLastChunks()
        {
            Transform slab = CreateSlab("Slab", 200f, 0f);
            Mesh full = slab.GetComponent<MeshFilter>().sharedMesh;
            LoogaRoadSlabLods.Apply(slab, full, _material, _network);

            Shape(full, 100f, 0f);

            Assert.IsTrue(LoogaRoadSlabLods.Apply(slab, full, _material, _network));
            Assert.AreEqual(2, Chunks(slab).Count);
        }

        [Test]
        public void ChunkWithoutAMeshIsBuiltAgain()
        {
            Transform slab = CreateSlab("Slab", 100f, 0.4f);
            Mesh full = slab.GetComponent<MeshFilter>().sharedMesh;
            LoogaRoadSlabLods.Apply(slab, full, _material, _network);
            slab.GetChild(0).Find("LOD2").GetComponent<MeshFilter>().sharedMesh = null;

            LoogaRoadSlabLods.Apply(slab, full, _material, _network);

            Assert.IsTrue(LoogaRoadSlabLods.HasChunks(slab));
        }

        private Transform CreateSlab(string name, float length, float bump)
        {
            var mesh = new Mesh { name = name };
            Shape(mesh, length, bump);
            AssetDatabase.CreateAsset(mesh, Folder + "/" + name + ".asset");
            var slab = new GameObject(name, typeof(MeshFilter), typeof(MeshRenderer)).transform;
            slab.GetComponent<MeshFilter>().sharedMesh = mesh;
            slab.GetComponent<MeshRenderer>().sharedMaterial = _material;
            return slab;
        }

        // Waves over the whole road, and a bump of 6 m around x = 325, the middle of a chunk.
        private static void Shape(Mesh mesh, float length, float bump)
        {
            int rows = Mathf.RoundToInt(length / Spacing);
            var vertices = new List<Vector3>();
            var road = new List<Vector4>();
            var joins = new List<Color32>();
            var triangles = new List<int>();
            for (int row = 0; row <= rows; row++)
            {
                for (int column = 0; column < Columns; column++)
                {
                    float x = row * Spacing;
                    float z = 10f + column * Spacing;
                    float height = 0.3f * Mathf.Sin(x * 0.11f) * Mathf.Cos(z * 0.23f);
                    height += bump * Mathf.Max(0f, 1f - Mathf.Abs(x - 325f) / 6f);
                    vertices.Add(new Vector3(x, height, z));
                    road.Add(new Vector4(column, x, 4.5f, 0.3f));
                    joins.Add(new Color32((byte)(column == 0 ? 255 : 0), 0, 0, 0));
                    if (row == rows || column == Columns - 1) continue;
                    int corner = row * Columns + column;
                    triangles.AddRange(new[] { corner, corner + 1, corner + Columns, corner + 1, corner + Columns + 1, corner + Columns });
                }
            }
            mesh.Clear();
            mesh.indexFormat = IndexFormat.UInt32;
            mesh.SetVertices(vertices);
            mesh.SetTriangles(triangles, 0);
            mesh.SetUVs(0, vertices.Select(vertex => new Vector2(vertex.x / 9f, vertex.z / 9f)).ToList());
            mesh.SetUVs(1, road);
            mesh.SetColors(joins);
            mesh.RecalculateNormals();
            mesh.RecalculateTangents();
            mesh.RecalculateBounds();
        }

        private static Dictionary<string, GameObject> Chunks(Transform slab)
        {
            return slab.Cast<Transform>().ToDictionary(chunk => chunk.name, chunk => chunk.gameObject);
        }

        private static void AssertSameChunks(Transform expected, Transform actual)
        {
            Dictionary<string, GameObject> chunks = Chunks(actual);
            Assert.AreEqual(expected.childCount, chunks.Count);
            foreach (Transform chunk in expected)
            {
                foreach (Transform level in chunk)
                {
                    string name = chunk.name + " " + level.name;
                    Mesh a = level.GetComponent<MeshFilter>().sharedMesh;
                    Mesh b = chunks[chunk.name].transform.Find(level.name).GetComponent<MeshFilter>().sharedMesh;
                    CollectionAssert.AreEqual(a.vertices, b.vertices, name);
                    CollectionAssert.AreEqual(a.normals, b.normals, name);
                    CollectionAssert.AreEqual(a.tangents, b.tangents, name);
                    CollectionAssert.AreEqual(a.colors32, b.colors32, name);
                    CollectionAssert.AreEqual(a.triangles, b.triangles, name);
                }
            }
        }
    }
}
