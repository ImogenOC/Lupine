using System.Numerics;
using NUnit.Framework;
using NUnit.Framework.Constraints;
using Robust.Server.Containers;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.UnitTesting.Server;

namespace Robust.Server.IntegrationTests.GameObjects;

/// <summary>
/// Lupine: with lookup.skip_contained, moving something only goes through the children known to be loose. Whatever comes
/// loose, by any way there is, has to follow in the lookup trees as it does without. See
/// EntityLookupSystem.LooseChildren.cs; in debug builds that also compares with all of the children on every move.
/// </summary>
[TestFixture(true)]
[TestFixture(false)]
internal sealed class LooseChildrenLookupTest(bool skip)
{
    /// <summary>What is known of someone with nothing loose on them: that, or nothing with the setting off.</summary>
    private IResolveConstraint NothingLoose => skip ? Is.Empty : Is.Null;

    [Test]
    public void CarriedThingsAreSkipped()
    {
        var world = new World(skip);
        var person = world.Person(out _, out var item);
        Assert.That(world.Loose(person), NothingLoose);

        world.Move(person, new Vector2(3, 4));
        world.AssertTrees();
        world.AssertNotInTree(item);
        Assert.That(world.Loose(person), NothingLoose, "a move that changes no children keeps what is known");
    }

    [Test]
    public void DroppedItemStaysAndPickedUpItemLeaves()
    {
        var world = new World(skip);
        var person = world.Person(out var hand, out var item);

        Assert.That(world.Containers.Remove(item, hand));
        Assert.That(world.Xform(item).ParentUid, Is.EqualTo(world.Map));
        world.Move(person, new Vector2(3, 4));
        world.AssertTrees();

        world.Move(item, new Vector2(-2, 1));
        Assert.That(world.Containers.Insert(item, hand));
        world.Move(person, new Vector2(5, 5));
        world.AssertTrees();
        world.AssertNotInTree(item);
    }

    [Test]
    public void ItemRemovedWithoutANewParentFollows()
    {
        var world = new World(skip);
        var person = world.Person(out var hand, out var item);

        Assert.That(world.Containers.Remove(item, hand, reparent: false));
        Assert.That(world.Xform(item).ParentUid, Is.EqualTo(person));
        world.Move(item, new Vector2(0.5f, 0));
        world.Move(person, new Vector2(3, 4));
        world.AssertTrees();
        world.AssertInTree(item);

        // And back, without changing parents.
        Assert.That(world.Containers.Insert(item, hand));
        world.Move(person, new Vector2(5, 5));
        world.AssertTrees();
        world.AssertNotInTree(item);
    }

    [Test]
    public void ItemMovedStraightToAnotherEntityFollowsThatOne()
    {
        var world = new World(skip);
        var person = world.Person(out _, out var item);
        var other = world.Person(out _, out _);

        // The container only finds out from the parent change.
        world.Xforms.SetCoordinates(item, new EntityCoordinates(other, new Vector2(0.5f, 0)));
        Assert.That(world.Containers.IsEntityInContainer(item), Is.False);

        world.Move(other, new Vector2(7, 1));
        world.Move(person, new Vector2(3, 4));
        world.AssertTrees();
        world.AssertInTree(item);
    }

    [Test]
    public void ChildAttachedWithoutAContainerFollows()
    {
        var world = new World(skip);
        var person = world.Person(out _, out _);

        var first = world.EntMan.SpawnAttachedTo(null, new EntityCoordinates(person, new Vector2(0.5f, 0)));
        world.Move(person, new Vector2(3, 4));
        world.AssertTrees();
        world.AssertInTree(first);

        var second = world.EntMan.SpawnAttachedTo(null, new EntityCoordinates(person, new Vector2(0, 0.5f)));
        world.EntMan.DeleteEntity(first);
        world.Move(person, new Vector2(5, 5));
        world.AssertTrees();
        world.AssertInTree(second);
        if (skip)
            Assert.That(world.Loose(person), Is.EqualTo(new[] { second }));
    }

    [Test]
    public void BuckledPersonFollowsTheirSeat()
    {
        var world = new World(skip);
        var seat = world.Person(out _, out _);
        var person = world.Person(out _, out var item);

        world.Xforms.SetCoordinates(person, new EntityCoordinates(seat, new Vector2(0, 0.25f)));
        world.Move(seat, new Vector2(3, 4));
        world.AssertTrees();
        world.AssertInTree(person);
        world.AssertNotInTree(item);

        world.Xforms.SetCoordinates(person, new EntityCoordinates(world.Map, new Vector2(3, 5)));
        world.Move(seat, new Vector2(8, 8));
        world.Move(person, new Vector2(1, 1));
        world.AssertTrees();
    }

    [Test]
    public void DeletedContainersLeaveNothingBehind()
    {
        var world = new World(skip);
        var person = world.Person(out var hand, out var item);
        var loose = world.EntMan.SpawnAttachedTo(null, new EntityCoordinates(person, new Vector2(0.5f, 0)));
        world.Move(person, new Vector2(1, 2));

        world.Containers.ShutdownContainer(hand);
        Assert.That(world.EntMan.EntityExists(item), Is.False);
        world.Move(person, new Vector2(3, 4));
        world.AssertTrees();

        // Emptied first: removing the component with things still in it trips a debug assert in DetachEntityInternal.
        world.Containers.ShutdownContainer(world.Containers.GetContainer(person, "body"));
        world.EntMan.RemoveComponent<ContainerManagerComponent>(person);
        world.Move(person, new Vector2(5, 5));
        world.AssertTrees();
        world.AssertInTree(loose);

        // A new one doesn't bring back what was known before.
        world.Containers.EnsureContainer<Container>(person, "new");
        world.Move(person, new Vector2(6, 5));
        world.AssertTrees();
        world.AssertInTree(loose);
    }

    [Test]
    public void NestedChildrenFollowOnlyOnceOutOfEveryContainer()
    {
        var world = new World(skip);
        var vehicle = world.Person(out _, out _);
        var person = world.Person(out var hand, out var bag);
        var pocket = world.Containers.EnsureContainer<Container>(bag, "pocket");
        var coin = world.EntMan.SpawnAttachedTo(null, new EntityCoordinates(world.Map, Vector2.Zero));
        Assert.That(world.Containers.Insert(coin, pocket));

        world.Xforms.SetCoordinates(person, new EntityCoordinates(vehicle, new Vector2(0, 0.25f)));
        var lamp = world.EntMan.SpawnAttachedTo(null, new EntityCoordinates(person, new Vector2(0.5f, 0)));
        world.Move(vehicle, new Vector2(3, 4));
        world.AssertTrees();
        world.AssertInTree(lamp);
        world.AssertNotInTree(coin);

        // Loose on the bag, which is still in a hand.
        Assert.That(world.Containers.Remove(coin, pocket, reparent: false));
        world.Move(vehicle, new Vector2(4, 4));
        world.AssertTrees();
        world.AssertNotInTree(coin);

        Assert.That(world.Containers.Remove(bag, hand, reparent: false));
        world.Move(vehicle, new Vector2(5, 5));
        world.AssertTrees();
        world.AssertInTree(bag);
        world.AssertInTree(coin);
    }

    [Test]
    public void ClearedFlagIsNoticed()
    {
        var world = new World(skip);
        var person = world.Person(out _, out var item);

        // Nothing should do this, but content can.
        world.EntMan.System<MetaDataSystem>().RemoveFlag(item, MetaDataFlags.InContainer);
        Assert.That(world.Loose(person), Is.Null);
    }

    [Test]
    public void RandomChangesKeepTheTreesRight([Values(1, 2, 3)] int seed)
    {
        var world = new World(skip);
        var random = new System.Random(seed);
        var entities = new List<EntityUid>();

        for (var step = 0; step < 1500; step++)
        {
            entities.RemoveAll(x => !world.EntMan.EntityExists(x));
            if (entities.Count < 5 || entities.Count < 40 && random.Next(8) == 0)
            {
                var spawned = world.EntMan.SpawnAttachedTo(null, new EntityCoordinates(world.Map, Position()));
                if (random.Next(3) != 0)
                    world.Containers.EnsureContainer<Container>(spawned, "storage");
                entities.Add(spawned);
                continue;
            }

            var uid = entities[random.Next(entities.Count)];
            var other = entities[random.Next(entities.Count)];
            switch (random.Next(8))
            {
                case 0:
                case 1:
                    if (world.Containers.TryGetContainer(other, "storage", out var storage)
                        && world.Containers.CanInsert(uid, storage))
                    {
                        Assert.That(world.Containers.Insert(uid, storage));
                    }

                    break;
                case 2:
                    if (world.Containers.TryGetContainingContainer((uid, null, null), out var container))
                        Assert.That(world.Containers.Remove(uid, container, reparent: random.Next(2) == 0));
                    break;
                case 3:
                    if (uid != other && !world.Xforms.ContainsEntity(uid, other))
                        world.Xforms.SetCoordinates(uid, new EntityCoordinates(other, Position() / 20));
                    break;
                case 4:
                    world.Xforms.SetCoordinates(uid, new EntityCoordinates(world.Map, Position()));
                    break;
                case 5 when random.Next(10) == 0:
                    world.EntMan.DeleteEntity(uid);
                    break;
                default:
                    // Contained things stay at zero.
                    if (!world.Containers.IsEntityInContainer(uid))
                        world.Move(uid, world.Xform(uid).ParentUid == world.Map ? Position() : Position() / 20);
                    break;
            }

            world.AssertTrees();
        }

        return;

        Vector2 Position() => new Vector2(random.NextSingle() - 0.5f, random.NextSingle() - 0.5f) * 20;
    }

    private sealed class World
    {
        public readonly IEntityManager EntMan;
        public readonly SharedTransformSystem Xforms;
        public readonly ContainerSystem Containers;
        public readonly EntityUid Map;
        private readonly BroadphaseComponent _broadphase;

        public World(bool skip)
        {
            var sim = RobustServerSimulation.NewSimulation().InitializeInstance();
            sim.Resolve<IConfigurationManager>().SetCVar(CVars.LookupSkipContained, skip);
            EntMan = sim.Resolve<IEntityManager>();
            Xforms = EntMan.System<SharedTransformSystem>();
            Containers = EntMan.System<ContainerSystem>();
            Map = sim.CreateMap().Uid;
            _broadphase = EntMan.GetComponent<BroadphaseComponent>(Map);
        }

        /// <summary>Someone with organs and something in their hand, who has moved, so that their children are known.</summary>
        public EntityUid Person(out Container hand, out EntityUid item)
        {
            var uid = EntMan.SpawnAttachedTo(null, new EntityCoordinates(Map, Vector2.Zero));
            var body = Containers.EnsureContainer<Container>(uid, "body");
            for (var i = 0; i < 3; i++)
            {
                Assert.That(Containers.Insert(EntMan.SpawnAttachedTo(null, new EntityCoordinates(Map, Vector2.Zero)), body));
            }

            hand = Containers.EnsureContainer<Container>(uid, "hand");
            item = EntMan.SpawnAttachedTo(null, new EntityCoordinates(Map, Vector2.Zero));
            Assert.That(Containers.Insert(item, hand));
            Move(uid, new Vector2(1, 1));
            return uid;
        }

        public TransformComponent Xform(EntityUid uid) => EntMan.GetComponent<TransformComponent>(uid);

        public EntityUid[]? Loose(EntityUid uid) => Xform(uid).LooseChildren;

        public void Move(EntityUid uid, Vector2 position) => Xforms.SetLocalPosition(uid, position);

        public void AssertInTree(EntityUid uid) => Assert.That(_broadphase.SundriesTree.Contains(uid), $"{uid} isn't in the tree");

        public void AssertNotInTree(EntityUid uid) => Assert.That(_broadphase.SundriesTree.Contains(uid), Is.False, $"{uid} is in the tree");

        /// <summary>
        /// Everything that is in no container, itself or by what it is on, is in the tree where it is in the world, and
        /// nothing else is.
        /// </summary>
        public void AssertTrees()
        {
            var expected = 0;
            var query = EntMan.AllEntityQueryEnumerator<TransformComponent>();
            while (query.MoveNext(out var uid, out var xform))
            {
                if (uid == Map || xform.MapUid != Map || Containers.IsEntityOrParentInContainer(uid))
                    continue;

                expected++;
                var bounds = _broadphase.SundriesTree.GetNodeBounds(in uid);
                Assert.That(bounds, Is.Not.Null, $"{uid} isn't in the tree");
                Assert.That((bounds!.Value.Center - Xforms.GetWorldPosition(uid)).Length(), Is.LessThan(0.01f),
                    $"{uid} is somewhere else in the tree");
            }

            Assert.That(_broadphase.SundriesTree.Count, Is.EqualTo(expected), "something is in the tree that shouldn't be");
        }
    }
}
