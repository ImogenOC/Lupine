using System.Numerics;
using NUnit.Framework;
using Robust.Shared.Maths;
using Robust.Shared.Physics;

namespace Robust.Shared.Tests.Physics
{
    [TestFixture]
    [TestOf(typeof(B2DynamicTree<>))]
    internal sealed class B2DynamicTree_Test
    {
        private static Box2[] aabbs1 =
        {
            ((Box2) default).Enlarged(1), //2x2 square
            ((Box2) default).Enlarged(2), //4x4 square
            new(-3, 3, -3, 3), // point off to the bottom left
            new(-3, -3, -3, -3), // point off to the top left
            new(3, 3, 3, 3), // point off to the bottom right
            new(3, -3, 3, -3), // point off to the top right
            ((Box2) default).Enlarged(1), //2x2 square
            ((Box2) default).Enlarged(2), //4x4 square
            ((Box2) default).Enlarged(1), //2x2 square
            ((Box2) default).Enlarged(2), //4x4 square
            ((Box2) default).Enlarged(1), //2x2 square
            ((Box2) default).Enlarged(2), //4x4 square
            ((Box2) default).Enlarged(1), //2x2 square
            ((Box2) default).Enlarged(2), //4x4 square
            ((Box2) default).Enlarged(3), //6x6 square
            new(-3, 3, -3, 3), // point off to the bottom left
            new(-3, -3, -3, -3), // point off to the top left
            new(3, 3, 3, 3), // point off to the bottom right
            new(3, -3, 3, -3), // point off to the top right
        };

        [Test]
        public void ClearReleasesOnlyAllocatedLeaves()
        {
            var tree = new B2DynamicTree<string>(capacity: 4);
            var expected = new HashSet<string>();

            // Do some bullshit to spam the tree.
            for (var i = 0; i < 100; i++)
            {
                var value = i.ToString();
                var id = tree.CreateProxy(Box2.UnitCentered.Translated(new Vector2(i, 0)), uint.MaxValue, value);
                if (i % 3 == 0)
                    tree.DestroyProxy(id);
                else
                    expected.Add(value);
            }

            tree.Rebuild(true);
            var capacity = tree.Capacity;
            var removed = new HashSet<string>();
            tree.Clear(ref removed, static (ref HashSet<string> values, in string value) =>
                Assert.That(values.Add(value), Is.True, "Each live leaf must be released exactly once"));
            Assert.That(removed, Is.EquivalentTo(expected));
            Assert.That(tree.NodeCount, Is.Zero);
            Assert.That(tree.ProxyCount, Is.Zero);
            Assert.That(tree.Capacity, Is.EqualTo(capacity));
            tree.Clear(ref removed, static (ref HashSet<string> values, in string value) => Assert.Fail("Already empty"));
            tree.Query(_ => { Assert.Fail("Cleared tree must not return leaves"); return false; }, Box2.UnitCentered.Enlarged(6767));

            var proxy = tree.CreateProxy(Box2.UnitCentered, uint.MaxValue, "new");
            tree.MoveProxy(proxy, Box2.UnitCentered.Enlarged(1));
            Assert.That(tree.GetUserData(proxy), Is.EqualTo("new"));
            tree.Rebuild(true);
            tree.DestroyProxy(proxy);
            Assert.That(tree.NodeCount, Is.Zero);
        }

        /// <summary>
        /// Lupine: a tree that leaves moved leaves where they are finds the same ones as a list, whatever comes, goes and
        /// moves, and its boxes stay as tight as those of one that doesn't.
        /// </summary>
        [Test]
        public void RefitFindsTheSame([Values] bool refit)
        {
            var random = new System.Random(1229);
            var tree = new B2DynamicTree<int> { RefitMoves = refit };
            var boxes = new Dictionary<int, (DynamicTree.Proxy Proxy, Box2 Box)>();
            var next = 0;

            for (var step = 0; step < 20_000; step++)
            {
                if (boxes.Count < 200 && random.Next(20) == 0 || boxes.Count == 0)
                {
                    var box = Around(new Vector2(random.NextSingle(), random.NextSingle()) * 40);
                    boxes[next] = (tree.CreateProxy(box, uint.MaxValue, next), box);
                    next++;
                    continue;
                }

                var key = boxes.Keys.ElementAt(random.Next(boxes.Count));
                var (proxy, old) = boxes[key];
                if (random.Next(100) == 0)
                {
                    tree.DestroyProxy(proxy);
                    boxes.Remove(key);
                    continue;
                }

                // Mostly small steps, now and then a jump, and sometimes none at all.
                var distance = random.Next(10) switch { 0 => 0f, 1 => 60f, _ => 0.3f };
                var offset = new Vector2(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * distance;
                var moved = distance == 0f ? old : Around(old.Center + offset);
                tree.MoveProxy(proxy, moved);
                boxes[key] = (proxy, moved);
                Assert.That(tree.GetFatAabb(proxy), Is.EqualTo(moved));

                if (step % 20 != 0)
                    continue;

                var area = Box2.CenteredAround(old.Center, new Vector2(6, 6));
                var found = new HashSet<int>();
                tree.Query(area, uint.MaxValue, (_, value) =>
                {
                    Assert.That(found.Add(value), "found twice");
                    return true;
                });
                Assert.That(found, Is.EquivalentTo(boxes.Where(x => x.Value.Box.Intersects(area)).Select(x => x.Key)));
                Assert.That(tree.ProxyCount, Is.EqualTo(boxes.Count));
            }

            foreach (var (proxy, _) in boxes.Values)
            {
                tree.DestroyProxy(proxy);
            }

            Assert.That(tree.NodeCount, Is.Zero);
            return;

            // Some are points, as entities without fixtures are.
            Box2 Around(Vector2 center)
            {
                var size = random.Next(4) == 0 ? 0f : 0.2f + random.NextSingle();
                return Box2.CenteredAround(center, new Vector2(size, size));
            }
        }

        [Test]
        public void InvalidIndicesThrow()
        {
            var tree = new B2DynamicTree<int>();
            Assert.Throws<IndexOutOfRangeException>(() =>
                tree.PartitionMid(new DynamicTree.Proxy[64], new Vector2[4], 64));
        }

        [Test]
        public void AddAndQuery()
        {
            var dt = new B2DynamicTree<int>();

            for (var i = 0; i < aabbs1.Length; ++i)
            {
                dt.CreateProxy(aabbs1[i], uint.MaxValue, i);
            }

            var point = new Vector2(0, 0);
            var box2 = Box2.CenteredAround(point, new Vector2(0.1f, 0.1f));

            var results = new HashSet<int>();

            dt.Query(proxy =>
            {
                results.Add(dt.GetUserData(proxy));
                return true;
            }, box2);

            Assert.Multiple(() =>
            {
                for (var i = 0; i < aabbs1.Length; i++)
                {
                    var aabb = aabbs1[i];

                    if (aabb.Intersects(box2))
                    {
                        Assert.That(results, Does.Contain(i));
                    }
                }
            });
        }

        [Test]
        public void RebuildFullPreservesQueries()
        {
            var dt = new B2DynamicTree<int>();

            for (var i = 0; i < aabbs1.Length; ++i)
            {
                dt.CreateProxy(aabbs1[i], uint.MaxValue, i);
            }

            dt.Rebuild(true);

            var point = new Vector2(0, 0);
            var box = Box2.CenteredAround(point, new Vector2(0.1f, 0.1f));
            var results = new HashSet<int>();

            dt.Query(proxy =>
            {
                results.Add(dt.GetUserData(proxy));
                return true;
            }, box);

            Assert.Multiple(() =>
            {
                for (var i = 0; i < aabbs1.Length; i++)
                {
                    if (aabbs1[i].Intersects(box))
                    {
                        Assert.That(results, Does.Contain(i));
                    }
                }
            });
        }
    }
}
