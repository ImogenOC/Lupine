using System.Linq;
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
/// Lupine: every physics step counts itself and the time of each phase. Metrics are process-wide and other tests step
/// physics alongside, so this only checks that each one moved.
/// </summary>
[TestFixture, TestOf(typeof(SharedPhysicsSystem))]
internal sealed class PhysicsPhaseMetrics_Test
{
    private static readonly string[] Phases =
        { "pre_solve", "broadphase", "collide", "build_islands", "solve_islands", "cleanup", "post_solve" };

    [Test]
    public void StepsAndPhasesAreCounted()
    {
        var sim = RobustServerSimulation.NewSimulation().InitializeInstance();
        var entManager = sim.Resolve<IEntityManager>();
        var physics = entManager.System<SharedPhysicsSystem>();
        var fixtures = entManager.System<FixtureSystem>();
        var map = sim.CreateMap().Uid;

        var uid = entManager.SpawnEntity(null, new EntityCoordinates(map, Vector2.Zero));
        var body = entManager.AddComponent<PhysicsComponent>(uid);
        physics.SetBodyType(uid, BodyType.Dynamic, body: body);
        var shape = new PolygonShape();
        shape.SetAsBox(0.25f, 0.25f);
        fixtures.CreateFixture(uid, "fix1", new Fixture(shape, 1, 1, true), body: body);
        physics.SetCanCollide(uid, true, body: body);
        physics.SetLinearVelocity(uid, new Vector2(1f, 0f), body: body);

        var steps = SharedPhysicsSystem.StepsRecorded;
        var seconds = Phases.Select(SharedPhysicsSystem.PhaseSecondsRecorded).ToArray();

        for (var i = 0; i < 5; i++)
        {
            physics.Update(1f / 30f);
        }

        Assert.Multiple(() =>
        {
            Assert.That(SharedPhysicsSystem.StepsRecorded, Is.GreaterThanOrEqualTo(steps + 5));
            for (var i = 0; i < Phases.Length; i++)
            {
                Assert.That(SharedPhysicsSystem.PhaseSecondsRecorded(Phases[i]), Is.GreaterThan(seconds[i]),
                    $"no time recorded for {Phases[i]}");
            }
        });
    }
}
