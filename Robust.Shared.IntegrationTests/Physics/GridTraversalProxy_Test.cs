using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;

namespace Robust.UnitTesting.Shared.Physics;

/// <summary>
/// Lupine: a grid that moves over something loose takes it aboard, which replaces its fixture proxies. The old ones
/// must not reach the contact search.
/// </summary>
[TestFixture, TestOf(typeof(SharedBroadphaseSystem))]
internal sealed class GridTraversalProxy_Test : RobustIntegrationTest
{
    private const string Prototype = @"
- type: entity
  id: GridTraversalProxyItem
  components:
  - type: Transform
  - type: Physics
    bodyType: Dynamic
  - type: Fixtures
    fixtures:
      fix1:
        shape:
          !type:PhysShapeCircle
          radius: 0.2
      fix2:
        shape:
          !type:PhysShapeCircle
          radius: 0.3
  - type: CollisionWake
";

    /// <summary>
    /// A sleeping item stops colliding as it comes aboard. An old proxy left in the buffer then trips an assert on a
    /// worker, which is logged as an error and fails the test.
    /// </summary>
    [Test]
    public async Task SleepingItemComesAboardWithoutErrors()
    {
        var (server, grid, item) = await Setup(asleep: true);
        var entManager = server.EntMan;

        await server.WaitPost(() => entManager.System<SharedTransformSystem>().SetWorldPosition(grid, Vector2.Zero));
        await server.WaitRunTicks(3);

        await server.WaitAssertion(() =>
        {
            Assert.That(entManager.GetComponent<TransformComponent>(item).GridUid, Is.EqualTo(grid));
            Assert.That(entManager.GetComponent<PhysicsComponent>(item).CanCollide, Is.False);
        });
    }

    [Test]
    public async Task OnlyCurrentProxiesAreQueued([Values] bool asleep)
    {
        var (server, grid, item) = await Setup(asleep);
        var entManager = server.EntMan;

        await server.WaitAssertion(() =>
        {
            var physics = entManager.System<SharedPhysicsSystem>();
            var fixtures = entManager.GetComponent<FixturesComponent>(item).Fixtures.Values;
            var before = fixtures.SelectMany(f => f.Proxies).ToHashSet();
            Assert.That(before, Has.Count.EqualTo(2));
            Assert.That(physics.MoveBuffer.Overlaps(before), Is.False, "Precondition: the item isn't queued itself.");

            entManager.System<SharedTransformSystem>().SetWorldPosition(grid, Vector2.Zero);
            entManager.System<SharedBroadphaseSystem>().FindGridContacts(physics.MovedGrids);

            Assert.That(entManager.GetComponent<TransformComponent>(item).GridUid, Is.EqualTo(grid));
            Assert.That(entManager.GetComponent<PhysicsComponent>(item).CanCollide, Is.EqualTo(!asleep));

            var after = fixtures.SelectMany(f => f.Proxies).ToHashSet();
            var queued = physics.MoveBuffer.Where(p => p.Entity == item).ToHashSet();
            Assert.That(after.Overlaps(before), Is.False);
            Assert.That(queued, Is.EquivalentTo(after));
        });

        await server.WaitRunTicks(3);
    }

    /// <summary>
    /// An item lying in open space at the origin, and a grid well away from it.
    /// </summary>
    private async Task<(ServerIntegrationInstance Server, EntityUid Grid, EntityUid Item)> Setup(bool asleep)
    {
        var server = StartServer(new ServerIntegrationOptions { ExtraPrototypes = Prototype });
        await server.WaitIdleAsync();
        var entManager = server.EntMan;

        Entity<MapGridComponent> grid = default;
        EntityUid item = default;
        await server.WaitPost(() =>
        {
            var maps = entManager.System<SharedMapSystem>();
            maps.CreateMap(out var mapId);
            grid = maps.CreateGridEntity(mapId);
            for (var x = -2; x < 2; x++)
            {
                for (var y = -2; y < 2; y++)
                {
                    maps.SetTile(grid, new Vector2i(x, y), new Tile(1));
                }
            }

            entManager.System<SharedTransformSystem>().SetWorldPosition(grid, new Vector2(50f, 50f));
            item = entManager.Spawn("GridTraversalProxyItem", new MapCoordinates(new Vector2(0.5f, 0.5f), mapId));
        });

        await server.WaitRunTicks(2);
        await server.WaitAssertion(() =>
        {
            var body = entManager.GetComponent<PhysicsComponent>(item);
            entManager.System<SharedPhysicsSystem>().SetAwake((item, body), !asleep);
            Assert.That(body.Awake, Is.EqualTo(!asleep));
            Assert.That(body.CanCollide);
            Assert.That(entManager.GetComponent<TransformComponent>(item).GridUid, Is.Null);
        });

        return (server, grid, item);
    }
}