using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Systems;

namespace Robust.UnitTesting.Shared.Physics;

/// <summary>
/// Lupine: a client never parks a paused body. Game states end a pause without raising an event, and the body has to be
/// simulated again when one does.
/// </summary>
[TestFixture, TestOf(typeof(SharedPhysicsSystem))]
internal sealed class ClientPausedBody_Test : RobustIntegrationTest
{
    [Test]
    public async Task PausedBodyStaysInTheAwakeSet()
    {
        var client = StartClient();
        await client.WaitIdleAsync();
        await client.WaitPost(() => client.ResolveDependency<Robust.Client.IBaseClient>().StartSinglePlayer());

        await client.WaitAssertion(() =>
        {
            IEntityManager entMan = client.EntMan;
            var physics = entMan.System<SharedPhysicsSystem>();
            var fixtures = entMan.System<FixtureSystem>();
            var metaData = entMan.System<MetaDataSystem>();
            var map = entMan.System<SharedMapSystem>().CreateMap();

            var uid = entMan.SpawnEntity(null, new EntityCoordinates(map, default));
            var body = entMan.AddComponent<PhysicsComponent>(uid);
            physics.SetBodyType(uid, BodyType.Dynamic, body: body);
            var shape = new PolygonShape();
            shape.SetAsBox(0.25f, 0.25f);
            fixtures.CreateFixture(uid, "fix1", new Fixture(shape, 0, 0, false), body: body);
            physics.SetCanCollide(uid, true, body: body);
            physics.WakeBody(uid, body: body);
            Assert.That(IsInAwakeSet(), "the body never woke up");

            metaData.SetEntityPaused(uid, true);
            Assert.Multiple(() =>
            {
                Assert.That(body.WakeOnUnpause, Is.False);
                Assert.That(IsInAwakeSet());
            });

            // What applying a game state does.
            entMan.GetComponent<MetaDataComponent>(uid).PauseTime = null;
            Assert.That(body.Awake && IsInAwakeSet(), "the body would no longer be simulated");

            bool IsInAwakeSet() => physics.AwakeBodies.Any(ent => ent.Owner == uid);
        });
    }
}
