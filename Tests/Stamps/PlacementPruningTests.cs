using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using UnityEditor.SceneManagement;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace LoogaSoft.Terrain.Stamps.Tests
{
    // The pruning of object stamps (LoogaObjectStamp.Pruning, StampPruning): within a stamp and against earlier stamps. A large prefab has a crown radius of
    // 4 m, a small one of 1 m (a child cube of 8 x 8 and 2 x 2 m). Two terrains are only keys here: the placements of a
    // stamp on both are pruned together.
    public sealed class PlacementPruningTests
    {
        private Scene _scene;
        private GameObject _large;
        private GameObject _small;
        private LoogaObjectStamp _stamp;
        private UnityEngine.Terrain _a;
        private UnityEngine.Terrain _b;

        [SetUp]
        public void SetUp()
        {
            _scene = EditorSceneManager.NewPreviewScene();
            _large = Prefab("Large", 8f);
            _small = Prefab("Small", 2f);
            var stampObject = new GameObject("Trees");
            SceneManager.MoveGameObjectToScene(stampObject, _scene);
            _stamp = stampObject.AddComponent<LoogaObjectStamp>();
            _stamp.SetPrototypes(new[] { new ObjectPrototype(_large), new ObjectPrototype(_small) });
            _a = TerrainKey("A");
            _b = TerrainKey("B");
        }

        [TearDown]
        public void TearDown()
        {
            EditorSceneManager.ClosePreviewScene(_scene);
        }

        [Test]
        public void LargestPlacementsStayAcrossTerrains()
        {
            _stamp.SetPruning(PlacementPruning.Crown, 1f);
            StampPlacements placements = Placements(false);

            // Large at 0 (radius 4) and at 30 with scale 0.5 (radius 2). Small (radius 1): 4.5 m from the large one is
            // nearer than 4 + 1, 6 m is not; 10 and 11 conflict with each other (the position hash decides which one
            // stays); 32.5 is 2.5 m from the scaled large one, nearer than 2 + 1.
            Assert.That(Xs(placements, 0), Is.EqualTo(new[] { 0f, 30f }), "large");
            float[] small = Xs(placements, 1);
            Assert.That(small.Length, Is.EqualTo(2), "small");
            Assert.That(small[0], Is.EqualTo(6f), "small at 6");
            Assert.That(small[1], Is.EqualTo(10f).Or.EqualTo(11f), "one of the small ones at 10 and 11");
            Assert.That(placements.Count, Is.EqualTo(4), "count of the kept placements");
            Assert.That(placements.GetLists(_stamp, _b)[1].Count, Is.EqualTo(1), "terrain B keeps the small one at 6");
            Assert.That(placements.RawLists(_stamp).Sum(pair => pair.Value.Sum(list => list.Count)), Is.EqualTo(7),
                "all candidates stay stored");
        }

        [Test]
        public void TerrainOfAPlacementDoesNotChangeTheResult()
        {
            _stamp.SetPruning(PlacementPruning.Crown, 1f);
            StampPlacements first = Placements(false);
            StampPlacements swapped = Placements(true);
            Assert.That(Xs(swapped, 0), Is.EqualTo(Xs(first, 0)), "large");
            Assert.That(Xs(swapped, 1), Is.EqualTo(Xs(first, 1)), "small");
        }

        [Test]
        public void PruningScaleLetsCrownsOverlap()
        {
            // At half the sum of the radii every small one stays: 4.5 m from the large one (2.5 needed), 10 and 11 just
            // touch (1 m apart, 1 needed), and 32.5 is 2.5 m from the scaled large one (1.5 needed).
            _stamp.SetPruning(PlacementPruning.Crown, 0.5f);
            StampPlacements placements = Placements(false);
            Assert.That(Xs(placements, 1), Is.EqualTo(new[] { 4.5f, 6f, 10f, 11f, 32.5f }), "small");
        }

        [Test]
        public void NoPruningKeepsEveryPlacement()
        {
            StampPlacements placements = Placements(false);
            Assert.That(placements.Count, Is.EqualTo(7));
        }

        [Test]
        public void SettingsChangePrunesAgain()
        {
            StampPlacements placements = Placements(false);
            Assert.That(placements.Count, Is.EqualTo(7), "off");
            _stamp.SetPruning(PlacementPruning.Crown, 1f);
            Assert.That(placements.Count, Is.EqualTo(4), "crown");
            _stamp.SetPruning(PlacementPruning.None);
            Assert.That(placements.Count, Is.EqualTo(7), "off again");
        }

        [Test]
        public void FieldSourcesPruneCurrentAndStoredTerrainsTogether()
        {
            _stamp.SetPruning(PlacementPruning.Crown, 1f);
            _stamp.SetFieldSource(PlacementFieldSource.CanopyAndFootprint);
            var stored = new StampPlacements();
            stored.Add(_stamp, _a, 0, Vector3.zero, Quaternion.identity, Vector3.one);
            // A stored placement of B that the current evaluation replaces.
            stored.Add(_stamp, _b, 1, new Vector3(20f, 0f, 0f), Quaternion.identity, Vector3.one);
            var current = new StampPlacements();
            current.Add(_stamp, _b, 1, new Vector3(4.5f, 0f, 0f), Quaternion.identity, Vector3.one);
            current.Add(_stamp, _b, 1, new Vector3(6f, 0f, 0f), Quaternion.identity, Vector3.one);
            var sources = new PlacementFieldSources { Stored = stored, Current = current };
            sources.Stamps.Add(_stamp);
            sources.CurrentTerrains.Add(_b);

            List<StampPlacements.Placement>[] b = sources.Get(_stamp, _b);
            Assert.That(b[1].Select(placement => placement.Position.x), Is.EqualTo(new[] { 6f }),
                "the stored large one on A prunes the current small one at 4.5; the stored one at 20 is replaced");
            Assert.That(sources.Get(_stamp, _a)[0].Count, Is.EqualTo(1), "the stored large one stays");
        }

        // A row of 4,000 random placements against the rule itself: visited from the largest step down, a placement stays
        // when no kept one is nearer than the sum of their radii.
        [Test]
        public void ManyPlacementsFollowTheRule()
        {
            _stamp.SetPruning(PlacementPruning.Crown, 1f);
            var random = new System.Random(7);
            var placements = new StampPlacements();
            for (int i = 0; i < 4000; i++)
            {
                var position = new Vector3((float)random.NextDouble() * 400f - 200f, 0f,
                    (float)random.NextDouble() * 400f - 200f);
                placements.Add(_stamp, i % 2 == 0 ? _a : _b, i % 3 == 0 ? 0 : 1, position, Quaternion.identity,
                    Vector3.one * (0.5f + (float)random.NextDouble()));
            }
            List<(Vector3 Position, float Radius)> kept = Discs(placements.Get(_stamp, 0), 4f);
            kept.AddRange(Discs(placements.Get(_stamp, 1), 1f));
            List<(Vector3 Position, float Radius)> all = Discs(placements.RawLists(_stamp).SelectMany(pair => pair.Value[0]), 4f);
            all.AddRange(Discs(placements.RawLists(_stamp).SelectMany(pair => pair.Value[1]), 1f));
            Assert.That(kept.Count, Is.InRange(500, 3500));
            foreach ((Vector3 position, float radius) in all)
            {
                bool isKept = kept.Contains((position, radius));
                bool near = kept.Any(other => other.Position != position &&
                    Vector3.Distance(other.Position, position) < (other.Radius + radius) * 0.9999f);
                Assert.That(near, Is.EqualTo(!isKept), "Placement at " + position);
            }
        }

        private static List<(Vector3 Position, float Radius)> Discs(IEnumerable<StampPlacements.Placement> placements,
            float radius)
        {
            return placements.Select(placement => (placement.Position, placement.Scale.x * radius)).ToList();
        }

        [Test]
        public void EarlierStampWinsOverALaterLargerPlacement()
        {
            (LoogaObjectStamp first, LoogaObjectStamp second) = TwoStamps();
            var placements = new StampPlacements();
            // The earlier stamp: a small one at 0. The later stamp: a large one 3 m away (nearer than 4 + 1) and one at
            // 40 m.
            placements.Add(first, _a, 1, Vector3.zero, Quaternion.identity, Vector3.one);
            placements.Add(second, _b, 0, new Vector3(3f, 0f, 0f), Quaternion.identity, Vector3.one);
            placements.Add(second, _b, 0, new Vector3(40f, 0f, 0f), Quaternion.identity, Vector3.one);

            Assert.That(placements.Get(first, 1).Count, Is.EqualTo(1), "the earlier small one stays");
            Assert.That(placements.Get(second, 0).Select(placement => placement.Position.x), Is.EqualTo(new[] { 40f }),
                "the later large one near it is removed");
        }

        [Test]
        public void HierarchyOrderDecidesWhichStampWins()
        {
            (LoogaObjectStamp first, LoogaObjectStamp second) = TwoStamps();
            var placements = new StampPlacements();
            placements.Add(first, _a, 1, Vector3.zero, Quaternion.identity, Vector3.one);
            placements.Add(second, _b, 0, new Vector3(3f, 0f, 0f), Quaternion.identity, Vector3.one);
            Assert.That(placements.Get(second, 0).Count, Is.Zero, "second after first");

            second.transform.SetSiblingIndex(0);
            // A hierarchy move shows in the next frame or after a settings change.
            second.MarkChanged();
            Assert.That(placements.Get(second, 0).Count, Is.EqualTo(1), "second before first");
            Assert.That(placements.Get(first, 1).Count, Is.Zero, "first after second");
        }

        [Test]
        public void StampWithoutPruningNeitherPrunesNorIsPruned()
        {
            (LoogaObjectStamp first, LoogaObjectStamp second) = TwoStamps();
            first.SetPruning(PlacementPruning.None);
            var placements = new StampPlacements();
            placements.Add(first, _a, 0, Vector3.zero, Quaternion.identity, Vector3.one);
            placements.Add(second, _b, 1, new Vector3(1f, 0f, 0f), Quaternion.identity, Vector3.one);
            Assert.That(placements.Get(first, 0).Count, Is.EqualTo(1), "no pruning");
            Assert.That(placements.Get(second, 1).Count, Is.EqualTo(1), "the stamp without pruning does not prune");
        }

        [Test]
        public void FieldSourcesPruneAgainstEarlierStoredStamps()
        {
            (LoogaObjectStamp first, LoogaObjectStamp second) = TwoStamps();
            second.SetFieldSource(PlacementFieldSource.CanopyAndFootprint);
            var stored = new StampPlacements();
            stored.Add(first, _a, 0, Vector3.zero, Quaternion.identity, Vector3.one);
            var current = new StampPlacements();
            current.Add(second, _b, 1, new Vector3(4.5f, 0f, 0f), Quaternion.identity, Vector3.one);
            current.Add(second, _b, 1, new Vector3(6f, 0f, 0f), Quaternion.identity, Vector3.one);
            var sources = new PlacementFieldSources { Stored = stored, Current = current };
            sources.Stamps.Add(first);
            sources.Stamps.Add(second);
            sources.CurrentTerrains.Add(_b);

            Assert.That(sources.Get(second, _b)[1].Select(placement => placement.Position.x), Is.EqualTo(new[] { 6f }),
                "the stored large one of the earlier stamp prunes the current small one at 4.5");
        }

        [Test]
        public void EqualRadiiHaveNoDirectionBias()
        {
            _stamp.SetPruning(PlacementPruning.Crown, 1f);
            var placements = new StampPlacements();
            // 200 pairs of small placements (radius 1) 1 m apart: one stays in each pair. Half of the pairs lie along x,
            // half along z. A position order would always keep the west or south one.
            for (int i = 0; i < 200; i++)
            {
                var west = new Vector3(i % 20 * 20f, 0f, i / 20 * 20f);
                Vector3 east = west + (i % 2 == 0 ? Vector3.right : Vector3.forward);
                placements.Add(_stamp, _a, 1, west, Quaternion.identity, Vector3.one);
                placements.Add(_stamp, _a, 1, east, Quaternion.identity, Vector3.one);
            }
            IReadOnlyList<StampPlacements.Placement> kept = placements.Get(_stamp, 1);
            Assert.That(kept.Count, Is.EqualTo(200), "one of each pair");
            int westKept = kept.Count(placement => Mathf.Repeat(placement.Position.x, 20f) < 0.5f &&
                Mathf.Repeat(placement.Position.z, 20f) < 0.5f);
            Assert.That(westKept, Is.InRange(60, 140), "the first of a pair stays in about half of the pairs");
        }

        [Test]
        public void SelfOnlyStampIsNotPrunedByEarlierStamps()
        {
            (LoogaObjectStamp first, LoogaObjectStamp second) = TwoStamps();
            second.SetPruning(PlacementPruning.Crown, 1f, true);
            var placements = new StampPlacements();
            placements.Add(first, _a, 0, Vector3.zero, Quaternion.identity, Vector3.one);
            // 4.5 m from the large one of the first stamp (4 + 1 = 5): kept, because the second stamp is self-only.
            placements.Add(second, _a, 1, new Vector3(4.5f, 0f, 0f), Quaternion.identity, Vector3.one);
            // 10 and 11 conflict with each other: one stays.
            placements.Add(second, _a, 1, new Vector3(10f, 0f, 0f), Quaternion.identity, Vector3.one);
            placements.Add(second, _a, 1, new Vector3(11f, 0f, 0f), Quaternion.identity, Vector3.one);
            Assert.That(placements.Get(first, 0).Count, Is.EqualTo(1), "first");
            float[] xs = placements.Get(second, 1).Select(placement => placement.Position.x).OrderBy(x => x).ToArray();
            Assert.That(xs.Length, Is.EqualTo(2), "second keeps 4.5 and one of 10 and 11");
            Assert.That(xs[0], Is.EqualTo(4.5f));
        }

        [Test]
        public void SelfOnlyStampDoesNotPruneLaterStamps()
        {
            (LoogaObjectStamp first, LoogaObjectStamp second) = TwoStamps();
            first.SetPruning(PlacementPruning.Crown, 1f, true);
            var placements = new StampPlacements();
            placements.Add(first, _a, 0, Vector3.zero, Quaternion.identity, Vector3.one);
            placements.Add(second, _a, 1, new Vector3(4.5f, 0f, 0f), Quaternion.identity, Vector3.one);
            Assert.That(placements.Get(second, 1).Count, Is.EqualTo(1), "the self-only first stamp does not prune");
            Assert.That(placements.Get(first, 0).Count, Is.EqualTo(1));
        }

        // Two pruning stamps (Crown, scale 1) with the prefabs of SetUp under one parent: first, then second.
        private (LoogaObjectStamp First, LoogaObjectStamp Second) TwoStamps()
        {
            var parent = new GameObject("Stamps");
            SceneManager.MoveGameObjectToScene(parent, _scene);
            LoogaObjectStamp Stamp(string name)
            {
                var stampObject = new GameObject(name);
                stampObject.transform.SetParent(parent.transform, false);
                var stamp = stampObject.AddComponent<LoogaObjectStamp>();
                stamp.SetPrototypes(new[] { new ObjectPrototype(_large), new ObjectPrototype(_small) });
                stamp.SetPruning(PlacementPruning.Crown, 1f);
                return stamp;
            }
            LoogaObjectStamp first = Stamp("First");
            return (first, Stamp("Second"));
        }

        // The placements of SetUp; swap moves each placement to the other terrain.
        private StampPlacements Placements(bool swap)
        {
            var placements = new StampPlacements();
            void Add(UnityEngine.Terrain terrain, int prototype, float x, float scale = 1f)
            {
                UnityEngine.Terrain target = swap ? terrain == _a ? _b : _a : terrain;
                placements.Add(_stamp, target, prototype, new Vector3(x, 0f, 0f), Quaternion.identity,
                    Vector3.one * scale);
            }
            Add(_a, 0, 0f);
            Add(_b, 1, 4.5f);
            Add(_b, 1, 6f);
            Add(_a, 1, 11f);
            Add(_a, 1, 10f);
            Add(_b, 0, 30f, 0.5f);
            Add(_a, 1, 32.5f);
            return placements;
        }

        private float[] Xs(StampPlacements placements, int prototype)
        {
            return placements.Get(_stamp, prototype).Select(placement => placement.Position.x).OrderBy(x => x).ToArray();
        }

        private GameObject Prefab(string name, float width)
        {
            var root = new GameObject(name);
            SceneManager.MoveGameObjectToScene(root, _scene);
            GameObject cube = GameObject.CreatePrimitive(PrimitiveType.Cube);
            cube.transform.SetParent(root.transform, false);
            cube.transform.localScale = new Vector3(width, 1f, width);
            return root;
        }

        private UnityEngine.Terrain TerrainKey(string name)
        {
            var terrainObject = new GameObject(name);
            SceneManager.MoveGameObjectToScene(terrainObject, _scene);
            return terrainObject.AddComponent<UnityEngine.Terrain>();
        }
    }
}
