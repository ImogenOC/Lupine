using System.Numerics;
using NUnit.Framework;
using Robust.Server.Physics;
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
/// Lupine: the tree sampler walks the map's and grids' broadphase trees and counts their nodes.
/// </summary>
[TestFixture, TestOf(typeof(BroadphaseTreeMetricsSystem))]
internal sealed class BroadphaseTreeMetrics_Test
{
    [Test]
    public void SamplesMapAndGridTrees()
    {
        var sim = RobustServerSimulation.NewSimulation()
            .RegisterEntitySystems(f => f.LoadExtraSystemType<BroadphaseTreeMetricsSystem>())
            .InitializeInstance();
        var entManager = sim.Resolve<IEntityManager>();
        var physics = entManager.System<SharedPhysicsSystem>();
        var fixtures = entManager.System<FixtureSystem>();
        var maps = entManager.System<SharedMapSystem>();
        var mapId = sim.CreateMap().MapId;
        var map = maps.GetMap(mapId);

        var grid = maps.CreateGridEntity(mapId);
        for (var x = 0; x < 4; x++)
        {
            maps.SetTile(grid, new Vector2i(x, 0), new Tile(1));
        }

        for (var i = 0; i < 8; i++)
        {
            var uid = entManager.SpawnEntity(null, new EntityCoordinates(map, new Vector2(20 + i, 20)));
            var body = entManager.AddComponent<PhysicsComponent>(uid);
            physics.SetBodyType(uid, BodyType.Dynamic, body: body);
            var shape = new PolygonShape();
            shape.SetAsBox(0.25f, 0.25f);
            fixtures.CreateFixture(uid, "fix1", new Fixture(shape, 1, 1, true), body: body);
            physics.SetCanCollide(uid, true, body: body);
        }

        var counted = entManager.System<BroadphaseTreeMetricsSystem>().Sample();
        Assert.That(counted, Is.GreaterThan(0));
    }
}
