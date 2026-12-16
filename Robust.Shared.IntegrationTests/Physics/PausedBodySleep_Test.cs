using System.Numerics;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;
using Robust.UnitTesting.Server;

namespace Robust.UnitTesting.Shared.Physics;

/// <summary>
/// Wolfgate: pausing an entity parks its awake body outside the solver's awake set without putting it to sleep, and
/// unpausing puts it back. Velocity and the Awake flag are untouched, and IgnorePaused bodies are never parked.
/// </summary>
[TestFixture, TestOf(typeof(SharedPhysicsSystem))]
internal sealed class PausedBodySleep_Test
{
    [Test]
    public void PausedAwakeBodyIsParkedAndKeepsItsVelocity()
    {
        var (entManager, physics, metaData, map) = Setup();
        var fixtures = entManager.System<FixtureSystem>();

        var awake = SpawnBody(entManager, fixtures, physics, map, Vector2.Zero);
        var asleep = SpawnBody(entManager, fixtures, physics, map, new Vector2(5f, 0f));
        physics.SetAwake(asleep, false);
        physics.SetLinearVelocity(awake, new Vector2(3f, 0f), body: awake.Comp);
        physics.SetAngularVelocity(awake, 1f, body: awake.Comp);

        Assert.That(physics.AwakeBodies.Count, Is.EqualTo(1));

        metaData.SetEntityPaused(awake, true);
        metaData.SetEntityPaused(asleep, true);

        Assert.Multiple(() =>
        {
            Assert.That(awake.Comp.Awake, Is.True, "pausing put the body to sleep");
            Assert.That(awake.Comp.WakeOnUnpause, Is.True);
            Assert.That(awake.Comp.LinearVelocity, Is.EqualTo(new Vector2(3f, 0f)), "pausing reset the velocity");
            Assert.That(awake.Comp.AngularVelocity, Is.EqualTo(1f));
            Assert.That(asleep.Comp.WakeOnUnpause, Is.False, "a body already asleep must not be parked");
            Assert.That(physics.AwakeBodies.Count, Is.EqualTo(0), "paused bodies left in the awake set");
        });

        metaData.SetEntityPaused(awake, false);
        metaData.SetEntityPaused(asleep, false);

        Assert.Multiple(() =>
        {
            Assert.That(awake.Comp.Awake, Is.True);
            Assert.That(awake.Comp.WakeOnUnpause, Is.False);
            Assert.That(awake.Comp.LinearVelocity, Is.EqualTo(new Vector2(3f, 0f)));
            Assert.That(asleep.Comp.Awake, Is.False, "unpausing woke a body that slept before the pause");
            Assert.That(physics.AwakeBodies.Count, Is.EqualTo(1));
        });
    }

    [Test]
    public void IgnorePausedBodyStaysInTheAwakeSet()
    {
        var (entManager, physics, metaData, map) = Setup();
        var body = SpawnBody(entManager, entManager.System<FixtureSystem>(), physics, map, Vector2.Zero);
        body.Comp.IgnorePaused = true;

        metaData.SetEntityPaused(body, true);

        Assert.Multiple(() =>
        {
            Assert.That(body.Comp.WakeOnUnpause, Is.False);
            Assert.That(physics.AwakeBodies.Count, Is.EqualTo(1), "an IgnorePaused body must keep simulating");
        });
    }

    [Test]
    public void ParkedBodyPutToSleepStaysAsleepAfterUnpause()
    {
        var (entManager, physics, metaData, map) = Setup();
        var body = SpawnBody(entManager, entManager.System<FixtureSystem>(), physics, map, Vector2.Zero);

        metaData.SetEntityPaused(body, true);
        physics.SetAwake(body, false);

        Assert.Multiple(() =>
        {
            Assert.That(body.Comp.Awake, Is.False);
            Assert.That(body.Comp.WakeOnUnpause, Is.False);
            Assert.That(physics.AwakeBodies.Count, Is.EqualTo(0));
        });

        metaData.SetEntityPaused(body, false);

        Assert.Multiple(() =>
        {
            Assert.That(body.Comp.Awake, Is.False);
            Assert.That(physics.AwakeBodies.Count, Is.EqualTo(0));
        });
    }

    [Test]
    public void DeletingAParkedBodyLeavesNothingBehind()
    {
        var (entManager, physics, metaData, map) = Setup();
        var body = SpawnBody(entManager, entManager.System<FixtureSystem>(), physics, map, Vector2.Zero);

        metaData.SetEntityPaused(body, true);
        entManager.DeleteEntity(body);

        Assert.That(physics.AwakeBodies.Count, Is.EqualTo(0));
    }

    [Test]
    public void ParkedBodyThatStopsCollidingStaysOutAfterUnpause()
    {
        var (entManager, physics, metaData, map) = Setup();
        var body = SpawnBody(entManager, entManager.System<FixtureSystem>(), physics, map, Vector2.Zero);

        metaData.SetEntityPaused(body, true);
        physics.SetCanCollide(body, false, body: body.Comp);
        metaData.SetEntityPaused(body, false);

        Assert.Multiple(() =>
        {
            Assert.That(body.Comp.Awake, Is.False);
            Assert.That(body.Comp.WakeOnUnpause, Is.False);
            Assert.That(physics.AwakeBodies.Count, Is.EqualTo(0));
        });
    }

    private static (IEntityManager, SharedPhysicsSystem, MetaDataSystem, EntityUid) Setup()
    {
        var sim = RobustServerSimulation.NewSimulation().InitializeInstance();
        var entManager = sim.Resolve<IEntityManager>();
        return (entManager, entManager.System<SharedPhysicsSystem>(), entManager.System<MetaDataSystem>(),
            sim.CreateMap().Uid);
    }

    private static Entity<PhysicsComponent> SpawnBody(IEntityManager entManager, FixtureSystem fixtures,
        SharedPhysicsSystem physics, EntityUid map, Vector2 position)
    {
        var uid = entManager.SpawnEntity(null, new EntityCoordinates(map, position));
        var body = entManager.AddComponent<PhysicsComponent>(uid);
        physics.SetBodyType(uid, BodyType.Dynamic, body: body);
        var shape = new PolygonShape();
        shape.SetAsBox(0.25f, 0.25f);
        fixtures.CreateFixture(uid, "fix1", new Fixture(shape, 0, 0, false), body: body);
        physics.SetCanCollide(uid, true, body: body);
        physics.WakeBody(uid, body: body);
        return (uid, body);
    }
}
