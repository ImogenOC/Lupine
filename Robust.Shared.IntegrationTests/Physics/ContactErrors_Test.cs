using System;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Collision.Shapes;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Events;
using Robust.Shared.Physics.Systems;
using Serilog.Events;

namespace Robust.UnitTesting.Shared.Physics;

/// <summary>
/// Lupine: a collision handler that throws on the server costs its own pair or contact. It used to end the physics step
/// for every map.
/// </summary>
[TestFixture, TestOf(typeof(SharedPhysicsSystem))]
internal sealed class ContactErrors_Test : RobustIntegrationTest
{
    /// <summary>
    /// The first pair throws in its filter event, so it doesn't collide. Everything else goes on.
    /// </summary>
    [Test]
    public async Task ThrowingFilterCostsOnlyItsPair()
    {
        var test = await Setup();
        await test.Server.WaitAssertion(() =>
        {
            var pairs = test.SpawnPairs(4);
            test.Comp(pairs[0].A).ThrowOn = ContactErrorStage.Prevent;

            test.AssertBystanderMoves(5);

            Assert.That(test.Contacts(pairs[0].A), Is.Zero);
            for (var i = 1; i < pairs.Length; i++)
            {
                Assert.That(test.Contacts(pairs[i].A), Is.EqualTo(1), $"pair {i}");
                Assert.That(test.Comp(pairs[i].A).Started, Is.EqualTo(1), $"pair {i}");
            }
        });
    }

    /// <summary>
    /// Whatever throws, nothing is left in the buffers to throw again next step.
    /// </summary>
    [Test]
    public async Task BuffersAreClearedAfterAThrow()
    {
        var test = await Setup();
        await test.Server.WaitAssertion(() =>
        {
            var (a, _) = test.SpawnPairs(1)[0];
            test.Comp(a).ThrowOn = ContactErrorStage.Prevent;
            Assert.That(test.Physics.MoveBuffer, Is.Not.Empty);

            var grid = test.Maps.CreateGridEntity(test.MapId);
            test.Maps.SetTile(grid, Vector2i.Zero, new Tile(1));
            test.Physics.MovedGrids.Add(grid);

            Assert.DoesNotThrow(() => test.EntMan.System<SharedBroadphaseSystem>().FindNewContacts());
            Assert.That(test.Physics.MoveBuffer, Is.Empty);
            Assert.That(test.Physics.MovedGrids, Is.Empty);
        });
    }

    /// <summary>
    /// The first contact's start event throws. The other entity of that contact, and every contact after it, still get
    /// theirs: they are marked as touching already, so it would never come again.
    /// </summary>
    [Test]
    public async Task ThrowingStartEventCostsNoOtherEvent()
    {
        var test = await Setup();
        await test.Server.WaitAssertion(() =>
        {
            var pairs = test.SpawnPairs(4);
            test.Comp(pairs[0].A).ThrowOn = ContactErrorStage.Start;
            test.Comp(pairs[0].B).ThrowOn = ContactErrorStage.None;

            test.AssertBystanderMoves(5);

            Assert.That(test.Comp(pairs[0].B).Started, Is.EqualTo(1));
            for (var i = 1; i < pairs.Length; i++)
            {
                Assert.That(test.Comp(pairs[i].A).Started, Is.EqualTo(1), $"pair {i}");
                Assert.That(test.Comp(pairs[i].B).Started, Is.EqualTo(1), $"pair {i}");
            }
        });
    }

    /// <summary>
    /// A contact that throws when it is filtered again is destroyed, and the scan goes on to the ones after it.
    /// </summary>
    [Test]
    public async Task ThrowingRefilterDestroysOnlyThatContact()
    {
        var test = await Setup();
        await test.Server.WaitAssertion(() =>
        {
            var pairs = test.SpawnPairs(4);
            test.Physics.Update(Step);
            Assert.That(pairs.Select(p => test.Contacts(p.A)), Is.All.EqualTo(1), "precondition");
            var before = test.Physics.ContactCount;

            var broadphase = test.EntMan.System<SharedBroadphaseSystem>();
            test.Comp(pairs[0].A).ThrowOn = ContactErrorStage.Prevent;
            foreach (var (a, _) in pairs)
            {
                broadphase.Refilter(a, test.EntMan.GetComponent<FixturesComponent>(a).Fixtures["fix1"]);
            }

            test.AssertBystanderMoves(5);

            Assert.That(test.Contacts(pairs[0].A), Is.Zero);
            Assert.That(test.Contacts(pairs[0].B), Is.Zero);
            Assert.That(test.Physics.ContactCount, Is.EqualTo(before - 1));
            Assert.That(pairs.Skip(1).Select(p => test.Contacts(p.A)), Is.All.EqualTo(1));
        });
    }

    /// <summary>
    /// A contact whose end event throws is still destroyed. It used to stay on both bodies, marked as being deleted, so
    /// nothing could ever remove it.
    /// </summary>
    [Test]
    public async Task ThrowingEndEventStillDestroysTheContact()
    {
        var test = await Setup();
        await test.Server.WaitAssertion(() =>
        {
            var pairs = test.SpawnPairs(2);
            test.Physics.Update(Step);
            Assert.That(test.Contacts(pairs[0].A), Is.EqualTo(1), "precondition");
            var before = test.Physics.ContactCount;

            test.Comp(pairs[0].A).ThrowOn = ContactErrorStage.End;
            Assert.DoesNotThrow(() => test.Physics.SetCanCollide(pairs[0].A, false));

            Assert.That(test.Contacts(pairs[0].A), Is.Zero);
            Assert.That(test.Contacts(pairs[0].B), Is.Zero);
            Assert.That(test.Comp(pairs[0].B).Ended, Is.EqualTo(1));
            Assert.That(test.Physics.ContactCount, Is.EqualTo(before - 1));
            test.AssertBystanderMoves(5);
        });
    }

    [Test]
    public async Task ThrowingGridPairDoesNotStopPhysics()
    {
        var test = await Setup();
        await test.Server.WaitAssertion(() =>
        {
            Entity<MapGridComponent> SpawnGrid(Vector2 pos)
            {
                var grid = test.Maps.CreateGridEntity(test.MapId);
                for (var x = 0; x < 3; x++)
                {
                    test.Maps.SetTile(grid, new Vector2i(x, 0), new Tile(1));
                }

                test.EntMan.EnsureComponent<ContactErrorTestComponent>(grid);
                test.Physics.SetBodyType(grid, BodyType.Dynamic);
                test.Xforms.SetWorldPosition(grid, pos);
                return grid;
            }

            var gridA = SpawnGrid(new Vector2(200f, 0f));
            var gridB = SpawnGrid(new Vector2(201.5f, 0.25f));
            var gridC = SpawnGrid(new Vector2(200f, 0.5f));
            test.Comp(gridB).ThrowOn = ContactErrorStage.Prevent;

            test.AssertBystanderMoves(1);
            Assert.That(test.Contacts(gridB), Is.Zero);
            Assert.That(test.Contacts(gridA), Is.EqualTo(test.Contacts(gridC)).And.Not.Zero);
            test.AssertBystanderMoves(5);
        });
    }

    /// <summary>
    /// A grid that moves over a loose item takes it aboard, which raises events while contacts are being found.
    /// </summary>
    [Test]
    public async Task ThrowingTraversalDoesNotStopPhysics()
    {
        var test = await Setup();
        await test.Server.WaitAssertion(() =>
        {
            var grid = test.Maps.CreateGridEntity(test.MapId);
            for (var x = -4; x < 4; x++)
            {
                test.Maps.SetTile(grid, new Vector2i(x, 0), new Tile(1));
            }

            test.Xforms.SetWorldPosition(grid, new Vector2(200f, 0f));
            var broken = test.SpawnBody(new Vector2(-2.5f, 0.5f), test.MapId);
            var item = test.SpawnBody(new Vector2(2.5f, 0.5f), test.MapId);
            test.AssertBystanderMoves(1);
            Assert.That(test.EntMan.GetComponent<TransformComponent>(item).GridUid, Is.Null, "precondition");

            test.Comp(broken).ThrowOn = ContactErrorStage.Parent;
            test.Xforms.SetWorldPosition(grid, Vector2.Zero);

            test.AssertBystanderMoves(5);
            Assert.That(test.Comp(broken).Thrown, Is.GreaterThan(0), "the handler should have been reached");
            Assert.That(test.EntMan.GetComponent<TransformComponent>(item).GridUid, Is.EqualTo(grid.Owner));

            // Shutting the server down detaches it too.
            test.Comp(broken).ThrowOn = ContactErrorStage.None;
        });
    }

    /// <summary>
    /// A body whose wake event throws is awake all the same, and is simulated.
    /// </summary>
    [Test]
    public async Task ThrowingWakeEventStillWakesTheBody()
    {
        var test = await Setup();
        await test.Server.WaitAssertion(() =>
        {
            var uid = test.SpawnBody(new Vector2(0f, 50f), test.MapId);
            var body = test.EntMan.GetComponent<PhysicsComponent>(uid);
            test.Physics.Update(Step);
            test.Physics.SetAwake((uid, body), false);

            test.Comp(uid).ThrowOn = ContactErrorStage.Wake;
            Assert.That(() => test.Physics.SetAwake((uid, body), true), Throws.TypeOf<InvalidOperationException>());
            test.Comp(uid).ThrowOn = ContactErrorStage.None;

            Assert.That(body.Awake);
            test.Physics.SetLinearVelocity(uid, new Vector2(1f, 0f), body: body);
            var before = test.Xforms.GetWorldPosition(uid).X;
            test.Physics.Update(Step);
            Assert.That(test.Xforms.GetWorldPosition(uid).X, Is.GreaterThan(before));
        });
    }

    /// <summary>
    /// A pair that throws every step is logged once, with both entities named.
    /// </summary>
    [Test]
    public async Task RepeatedThrowIsLoggedOnce()
    {
        var test = await Setup();
        await test.Server.WaitAssertion(() =>
        {
            var log = new LogCatcher();
            test.Server.ResolveDependency<ILogManager>().RootSawmill.AddHandler(log);

            var pairs = test.SpawnPairs(2);
            var (a, b) = pairs[0];
            test.Comp(a).ThrowOn = ContactErrorStage.Prevent;
            for (var i = 0; i < 10; i++)
            {
                test.EntMan.System<SharedBroadphaseSystem>()
                    .TouchProxies(test.EntMan.GetComponent<FixturesComponent>(a).Fixtures["fix1"]);
                test.Physics.Update(Step);
            }

            test.Server.ResolveDependency<ILogManager>().RootSawmill.RemoveHandler(log);

            Assert.That(test.Comp(a).Thrown, Is.GreaterThanOrEqualTo(10));

            var lines = log.CaughtLogs
                .Where(l => l.Level >= LogEventLevel.Error)
                .Select(l => l.RenderMessage())
                .ToArray();
            Assert.That(lines, Has.Length.EqualTo(1));
            Assert.That(lines[0], Does.Contain(test.EntMan.ToPrettyString(a).ToString()));
            Assert.That(lines[0], Does.Contain(test.EntMan.ToPrettyString(b).ToString()));
        });
    }

    private const float Step = 0.05f;

    private async Task<TestWorld> Setup()
    {
        // The errors are logged on purpose; these tests are about physics carrying on.
        var server = StartServer(new ServerIntegrationOptions { Pool = false, FailureLogLevel = LogLevel.Fatal });
        await server.WaitIdleAsync();

        TestWorld world = default!;
        await server.WaitPost(() => world = new TestWorld(server));
        return world;
    }

    private sealed class TestWorld
    {
        public readonly ServerIntegrationInstance Server;
        public readonly IEntityManager EntMan;
        public readonly SharedPhysicsSystem Physics;
        public readonly SharedMapSystem Maps;
        public readonly SharedTransformSystem Xforms;
        public readonly MapId MapId;

        private readonly EntityUid _bystander;

        public TestWorld(ServerIntegrationInstance server)
        {
            Server = server;
            EntMan = server.EntMan;
            Physics = EntMan.System<SharedPhysicsSystem>();
            Maps = EntMan.System<SharedMapSystem>();
            Xforms = EntMan.System<SharedTransformSystem>();
            Maps.CreateMap(out MapId);

            Maps.CreateMap(out var otherMap);
            _bystander = SpawnBody(Vector2.Zero, otherMap);
            Physics.SetLinearVelocity(_bystander, new Vector2(1f, 0f));
        }

        public ContactErrorTestComponent Comp(EntityUid uid) => EntMan.GetComponent<ContactErrorTestComponent>(uid);

        public int Contacts(EntityUid uid) => EntMan.GetComponent<PhysicsComponent>(uid).ContactCount;

        public EntityUid SpawnBody(Vector2 pos, MapId map)
        {
            var uid = EntMan.Spawn(null, new MapCoordinates(pos, map));
            var body = EntMan.AddComponent<PhysicsComponent>(uid);
            EntMan.AddComponent<ContactErrorTestComponent>(uid);
            Physics.SetBodyType(uid, BodyType.Dynamic, body: body);
            Physics.SetSleepingAllowed(uid, body, false);
            Physics.SetLinearDamping(uid, body, 0f);

            // Not hard, so that a pair stays where it is.
            EntMan.System<FixtureSystem>()
                .CreateFixture(uid, "fix1", new Fixture(new PhysShapeCircle(0.4f), 1, 1, false), body: body);
            Physics.WakeBody(uid, body: body);
            return uid;
        }

        /// <summary>Overlapping pairs, far from each other.</summary>
        public (EntityUid A, EntityUid B)[] SpawnPairs(int count)
        {
            return Enumerable.Range(0, count)
                .Select(i => (SpawnBody(new Vector2(i * 10f, 50f), MapId), SpawnBody(new Vector2(i * 10f + 0.2f, 50f), MapId)))
                .ToArray();
        }

        /// <summary>Runs physics, and checks that a body on another map moves in every step.</summary>
        public void AssertBystanderMoves(int steps)
        {
            for (var i = 0; i < steps; i++)
            {
                var before = Xforms.GetWorldPosition(_bystander).X;
                Assert.DoesNotThrow(() => Physics.Update(Step));
                Assert.That(Xforms.GetWorldPosition(_bystander).X, Is.GreaterThan(before), $"physics stopped in step {i}");
            }
        }
    }
}

internal enum ContactErrorStage : byte
{
    None,
    Prevent,
    Start,
    End,
    Parent,
    Wake,
}

[RegisterComponent]
internal sealed partial class ContactErrorTestComponent : Component
{
    public ContactErrorStage ThrowOn;
    public int Thrown;
    public int Started;
    public int Ended;
}

internal sealed partial class ContactErrorTestSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<ContactErrorTestComponent, PreventCollideEvent>(OnPrevent);
        SubscribeLocalEvent<ContactErrorTestComponent, StartCollideEvent>(OnStart);
        SubscribeLocalEvent<ContactErrorTestComponent, EndCollideEvent>(OnEnd);
        SubscribeLocalEvent<ContactErrorTestComponent, EntParentChangedMessage>(OnParent);
        SubscribeLocalEvent<ContactErrorTestComponent, PhysicsWakeEvent>(OnWake);
    }

    private void OnPrevent(Entity<ContactErrorTestComponent> ent, ref PreventCollideEvent args)
    {
        MaybeThrow(ent, ContactErrorStage.Prevent);
    }

    private void OnStart(Entity<ContactErrorTestComponent> ent, ref StartCollideEvent args)
    {
        MaybeThrow(ent, ContactErrorStage.Start);
        ent.Comp.Started++;
    }

    private void OnEnd(Entity<ContactErrorTestComponent> ent, ref EndCollideEvent args)
    {
        MaybeThrow(ent, ContactErrorStage.End);
        ent.Comp.Ended++;
    }

    private void OnParent(Entity<ContactErrorTestComponent> ent, ref EntParentChangedMessage args)
    {
        MaybeThrow(ent, ContactErrorStage.Parent);
    }

    private void OnWake(Entity<ContactErrorTestComponent> ent, ref PhysicsWakeEvent args)
    {
        MaybeThrow(ent, ContactErrorStage.Wake);
    }

    private static void MaybeThrow(Entity<ContactErrorTestComponent> ent, ContactErrorStage stage)
    {
        if (ent.Comp.ThrowOn != stage)
            return;

        ent.Comp.Thrown++;
        throw new InvalidOperationException($"Test exception in {stage}");
    }
}
