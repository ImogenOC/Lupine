using System.Numerics;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;
using Robust.UnitTesting.Server;

namespace Robust.UnitTesting.Shared.Physics;

/// <summary>
/// Lupine: an entity given its own proxy margin keeps a fat box in the tree. Moves inside it leave the tree alone,
/// a move out of it refits the box, and a body that moves into it still collides.
/// </summary>
[TestFixture, TestOf(typeof(EntityLookupSystem))]
internal sealed class ProxyMargin_Test
{
    private const float Dt = 1f / 30f;
    private const float Margin = 2f;

    [Test]
    public void FatBoxHoldsUntilTheBodyLeavesIt()
    {
        var sim = RobustServerSimulation.NewSimulation().InitializeInstance();
        var ent = sim.Resolve<IEntityManager>();
        var lookup = ent.System<EntityLookupSystem>();
        var xforms = ent.System<SharedTransformSystem>();
        var map = sim.CreateMap().Uid;

        var uid = SpawnBox(ent, map, Vector2.Zero, BodyType.Kinematic, 0, 1);
        lookup.SetProxyMargin(uid, Margin);
        xforms.SetLocalPosition(uid, new Vector2(0.01f, 0f));
        var proxy = Proxy(ent, uid);
        var fat = proxy.FatAABB;
        Assert.That(fat.Width, Is.EqualTo(proxy.AABB.Width + 2 * Margin).Within(1e-4f), "the fat box isn't the margin wide");

        xforms.SetLocalPosition(uid, new Vector2(1f, 0.5f));
        Assert.Multiple(() =>
        {
            Assert.That(proxy.FatAABB, Is.EqualTo(fat), "a move inside the fat box refitted it");
            Assert.That(proxy.AABB.Center.X, Is.EqualTo(1f).Within(1e-4f), "the exact box didn't follow the body");
        });

        xforms.SetLocalPosition(uid, new Vector2(5f, 0f));
        Assert.That(proxy.FatAABB, Is.Not.EqualTo(fat), "a move out of the fat box left it behind");
        Assert.That(proxy.FatAABB.Center.X, Is.EqualTo(5f).Within(1e-4f));

        lookup.SetProxyMargin(uid, 0f);
        xforms.SetLocalPosition(uid, new Vector2(5.5f, 0f));
        Assert.That(proxy.FatAABB, Is.EqualTo(proxy.AABB), "clearing the margin kept a fat box");

        lookup.SetProxyMargin(uid, Margin);
        var before = lookup.ProxyMarginCount;
        ent.DeleteEntity(uid);
        Assert.That(lookup.ProxyMarginCount, Is.EqualTo(before - 1), "a deleted entity kept its margin");
    }

    [TestCase(float.PositiveInfinity, EntityLookupSystem.MaxProxyMargin)]
    [TestCase(1e9f, EntityLookupSystem.MaxProxyMargin)]
    [TestCase(float.NaN, 0f)]
    public void MarginIsLimited(float margin, float expected)
    {
        var sim = RobustServerSimulation.NewSimulation().InitializeInstance();
        var ent = sim.Resolve<IEntityManager>();
        var uid = SpawnBox(ent, sim.CreateMap().Uid, Vector2.Zero, BodyType.Kinematic, 0, 1);

        ent.System<EntityLookupSystem>().SetProxyMargin(uid, margin);
        ent.System<SharedTransformSystem>().SetLocalPosition(uid, new Vector2(0.5f, 0f));

        var proxy = Proxy(ent, uid);
        Assert.That(proxy.FatAABB.Width, Is.EqualTo(proxy.AABB.Width + 2 * expected).Within(1e-3f));
    }

    [Test]
    public void MoverStillCollidesInsideTheFatBox()
    {
        var sim = RobustServerSimulation.NewSimulation().InitializeInstance();
        var ent = sim.Resolve<IEntityManager>();
        var lookup = ent.System<EntityLookupSystem>();
        var physics = ent.System<SharedPhysicsSystem>();
        var xforms = ent.System<SharedTransformSystem>();
        var map = sim.CreateMap().Uid;

        // A wall with an empty mask, like a ship shield's edge: only movers pair with it.
        var wall = SpawnBox(ent, map, Vector2.Zero, BodyType.Kinematic, 1, 0);
        lookup.SetProxyMargin(wall, Margin);
        xforms.SetLocalPosition(wall, new Vector2(0.5f, 0f));

        var round = SpawnBox(ent, map, new Vector2(-6f, 0f), BodyType.Dynamic, 0, 1);
        var body = ent.GetComponent<PhysicsComponent>(round);
        physics.SetLinearVelocity(round, new Vector2(30f, 0f), body: body);

        var touched = false;
        for (var i = 0; i < 15 && !touched; i++)
        {
            // The wall keeps moving inside its fat box, so it is never re-paired itself.
            xforms.SetLocalPosition(wall, new Vector2(0.5f + 0.02f * i, 0f));
            physics.Update(Dt);
            touched = physics.GetTouchingContacts(round) > 0;
        }

        Assert.That(touched, "a body moving into a fat-boxed wall never touched it");
    }

    private static EntityUid SpawnBox(IEntityManager ent, EntityUid map, Vector2 position, BodyType type, int layer, int mask)
    {
        var physics = ent.System<SharedPhysicsSystem>();
        var fixtures = ent.System<FixtureSystem>();
        var uid = ent.SpawnEntity(null, new EntityCoordinates(map, position));
        var body = ent.AddComponent<PhysicsComponent>(uid);
        physics.SetBodyType(uid, type, body: body);
        physics.SetSleepingAllowed(uid, body, false);
        var shape = new PolygonShape();
        shape.SetAsBox(0.5f, 0.5f);
        fixtures.CreateFixture(uid, "fix1", new Fixture(shape, layer, mask, true), body: body);
        physics.SetCanCollide(uid, true, body: body);
        physics.WakeBody(uid, body: body);
        return uid;
    }

    private static FixtureProxy Proxy(IEntityManager ent, EntityUid uid)
    {
        var fixture = ent.GetComponent<FixturesComponent>(uid).Fixtures["fix1"];
        Assert.That(fixture.ProxyCount, Is.EqualTo(1), "the body has no proxy");
        return fixture.Proxies[0];
    }
}
