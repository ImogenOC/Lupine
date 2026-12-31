using System.Linq;
using System.Numerics;
using NUnit.Framework;
using Robust.Shared;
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
/// Lupine: a body that wakes during the pause is parked too, such as one made on a paused map.
/// </summary>
[TestFixture, TestOf(typeof(SharedPhysicsSystem))]
internal sealed class PausedBodySleep_Test
{
    private const string Prototypes = @"
- type: entity
  id: ParkedBody
  components:
  - type: Physics
    bodyType: Dynamic
  - type: Fixtures

- type: entity
  id: IgnorePausedBody
  components:
  - type: Physics
    bodyType: Dynamic
    ignorePaused: true
  - type: Fixtures
";

    /// <summary>
    /// An entity made on a paused map is paused before its body starts, so the pause event finds nothing to park.
    /// </summary>
    [Test]
    public void BodyMadeOnAPausedMapIsParkedUntilTheMapResumes()
    {
        var (entManager, physics, _, map) = Setup();
        var maps = entManager.System<SharedMapSystem>();
        maps.SetPaused(map, true);

        var uid = SpawnPrototype(entManager, "ParkedBody", map, Vector2.Zero);
        var body = entManager.GetComponent<PhysicsComponent>(uid);
        var xform = entManager.GetComponent<TransformComponent>(uid);
        physics.SetLinearVelocity(uid, new Vector2(3f, 0f), body: body);
        entManager.TickUpdate(0.1f, false);

        Assert.Multiple(() =>
        {
            Assert.That(entManager.IsPaused(uid), Is.True);
            Assert.That(body.Awake, Is.True);
            Assert.That(body.WakeOnUnpause, Is.True);
            Assert.That(physics.AwakeBodies, Is.Empty, "a body made on a paused map was left in the awake set");
            Assert.That(body.LinearVelocity, Is.EqualTo(new Vector2(3f, 0f)));
            Assert.That(xform.LocalPosition, Is.EqualTo(Vector2.Zero), "a paused body moved");
        });

        maps.SetPaused(map, false);
        Assert.Multiple(() =>
        {
            Assert.That(body.WakeOnUnpause, Is.False);
            Assert.That(InAwakeSet(physics, uid), "the body stayed out of the awake set after the pause");
        });

        entManager.TickUpdate(0.1f, false);
        Assert.That(xform.LocalPosition.X, Is.GreaterThan(0f), "the body isn't simulated after the pause");
    }

    [Test]
    public void BodyThatLeavesAPausedMapIsSimulated()
    {
        var (entManager, physics, _, map) = Setup();
        var maps = entManager.System<SharedMapSystem>();
        var paused = maps.CreateMap();
        maps.SetPaused(paused, true);

        var uid = SpawnPrototype(entManager, "ParkedBody", paused, Vector2.Zero);
        Assert.That(physics.AwakeBodies, Is.Empty);

        entManager.System<SharedTransformSystem>().SetCoordinates(uid, new EntityCoordinates(map, Vector2.Zero));
        Assert.That(InAwakeSet(physics, uid), "the body stayed out of the awake set on the running map");

        entManager.System<SharedTransformSystem>().SetCoordinates(uid, new EntityCoordinates(paused, Vector2.Zero));
        Assert.That(physics.AwakeBodies, Is.Empty);
    }

    [Test]
    public void BodyWokenDuringAPauseIsParked()
    {
        var (entManager, physics, metaData, map) = Setup();
        var body = SpawnBody(entManager, entManager.System<FixtureSystem>(), physics, map, Vector2.Zero);
        physics.SetAwake(body, false);
        metaData.SetEntityPaused(body, true);

        physics.WakeBody(body, body: body.Comp);
        Assert.Multiple(() =>
        {
            Assert.That(body.Comp.Awake, Is.True);
            Assert.That(body.Comp.WakeOnUnpause, Is.True);
            Assert.That(physics.AwakeBodies, Is.Empty);
        });

        metaData.SetEntityPaused(body, false);
        Assert.Multiple(() =>
        {
            Assert.That(body.Comp.Awake, Is.True);
            Assert.That(body.Comp.WakeOnUnpause, Is.False);
            Assert.That(InAwakeSet(physics, body));
        });
    }

    /// <summary>
    /// Bodies made on top of each other start touching once the pause ends, not during it.
    /// </summary>
    [Test]
    public void BodiesMadeTouchingOnAPausedMapCollideAfterIt()
    {
        var (entManager, physics, _, map) = Setup();
        var maps = entManager.System<SharedMapSystem>();
        maps.SetPaused(map, true);

        var one = SpawnPrototype(entManager, "ParkedBody", map, Vector2.Zero);
        var other = SpawnPrototype(entManager, "ParkedBody", map, new Vector2(0.3f, 0f));
        entManager.TickUpdate(0.1f, false);
        entManager.TickUpdate(0.1f, false);
        Assert.That(physics.GetTouchingContacts(one), Is.Zero);

        maps.SetPaused(map, false);
        entManager.TickUpdate(0.1f, false);
        Assert.Multiple(() =>
        {
            Assert.That(physics.GetTouchingContacts(one), Is.EqualTo(1), "the pair never started touching");
            Assert.That(physics.GetTouchingContacts(other), Is.EqualTo(1));
        });
    }

    [Test]
    public void IgnorePausedBodyMadeOnAPausedMapIsSimulated()
    {
        var (entManager, physics, _, map) = Setup();
        entManager.System<SharedMapSystem>().SetPaused(map, true);

        var uid = SpawnPrototype(entManager, "IgnorePausedBody", map, Vector2.Zero);
        Assert.Multiple(() =>
        {
            Assert.That(entManager.GetComponent<PhysicsComponent>(uid).WakeOnUnpause, Is.False);
            Assert.That(InAwakeSet(physics, uid), "an IgnorePaused body must keep simulating");
        });
    }

    [Test]
    public void NothingIsParkedWithTheSettingOff()
    {
        var (entManager, physics, _, map) = Setup(false);
        var maps = entManager.System<SharedMapSystem>();
        maps.SetPaused(map, true);

        var uid = SpawnPrototype(entManager, "ParkedBody", map, Vector2.Zero);
        Assert.That(InAwakeSet(physics, uid));

        maps.SetPaused(map, false);
        Assert.That(InAwakeSet(physics, uid));
    }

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

    private static bool InAwakeSet(SharedPhysicsSystem physics, EntityUid uid)
    {
        return physics.AwakeBodies.Any(ent => ent.Owner == uid);
    }

    private static (IEntityManager, SharedPhysicsSystem, MetaDataSystem, EntityUid) Setup(bool park = true)
    {
        var sim = RobustServerSimulation.NewSimulation()
            .RegisterPrototypes(prototypes => prototypes.LoadString(Prototypes))
            .ChangeCVar(config => config.SetCVar(CVars.PhysicsSleepPausedBodies, park))
            .InitializeInstance();
        var entManager = sim.Resolve<IEntityManager>();
        return (entManager, entManager.System<SharedPhysicsSystem>(), entManager.System<MetaDataSystem>(),
            sim.CreateMap().Uid);
    }

    /// <summary>
    /// Spawns a prototype the way SpawnEntity does. The simulation can't read a fixture from YAML, so it is added here,
    /// before the body starts.
    /// </summary>
    private static EntityUid SpawnPrototype(IEntityManager entManager, string prototype, EntityUid map, Vector2 position)
    {
        var uid = entManager.CreateEntityUninitialized(prototype, new EntityCoordinates(map, position));
        entManager.GetComponent<FixturesComponent>(uid).Fixtures.Add("fix1", new Fixture(new PhysShapeCircle(0.35f), 1, 1, true));
        entManager.InitializeAndStartEntity(uid);
        return uid;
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
