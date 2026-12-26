using System;
using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Client.GameStates;
using Robust.Server.GameStates;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Log;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Player;
using Serilog.Events;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: a component whose state can't be made is left out of game states, and a session whose state can't be built
/// loses only that tick. Either used to empty the screen of everyone who had it in view.
/// </summary>
public sealed class PvsStateErrorTest : RobustIntegrationTest
{
    [Test]
    public async Task ThrowingComponentIsLeftOutAndLoggedOnce([Values] PvsStateErrorStage stage)
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var (player, session, others) = await Join(client, server, 1);
        var other = others[0];
        var entMan = server.EntMan;
        var log = new LogCatcher();

        EntityUid broken = default;
        await server.WaitPost(() =>
        {
            broken = entMan.SpawnAttachedTo(null, entMan.GetComponent<TransformComponent>(player).Coordinates);
            entMan.AddComponent<PvsStateErrorTestComponent>(broken);
        });

        await RunTicksSync(server, client, 10);
        var clientBroken = client.EntMan.GetEntity(entMan.GetNetEntity(broken));
        var clientOther = client.EntMan.GetEntity(entMan.GetNetEntity(other));
        Assert.That(client.EntMan.HasComponent<PvsStateErrorTestComponent>(clientBroken), "precondition");

        await server.WaitPost(() =>
        {
            server.ResolveDependency<ILogManager>().RootSawmill.AddHandler(log);
            entMan.GetComponent<PvsStateErrorTestComponent>(broken).ThrowOn = stage;

            // Makes states list every component, so that clients remove what isn't listed.
            entMan.AddComponent<PvsOwnerOnlyTestComponent>(broken);
            entMan.RemoveComponent<PvsOwnerOnlyTestComponent>(broken);
        });

        for (var i = 0; i < 5; i++)
        {
            await server.WaitPost(() =>
            {
                entMan.Dirty(broken, entMan.GetComponent<PvsStateErrorTestComponent>(broken));
                entMan.System<MetaDataSystem>().SetEntityName(broken, $"name {i}");
                entMan.System<SharedTransformSystem>().SetLocalPosition(other, new Vector2(i, 1f));
            });
            await RunTicksSync(server, client, 1);
        }

        // Also for a client that asks for everything.
        await client.WaitPost(() =>
            ((ClientGameStateManager) client.ResolveDependency<IClientGameStateManager>()).RequestFullState());
        await RunTicksSync(server, client, 10);
        await server.WaitPost(() => server.ResolveDependency<ILogManager>().RootSawmill.RemoveHandler(log));

        await client.WaitAssertion(() =>
        {
            AssertInView(client, clientBroken);
            AssertInView(client, clientOther);
            Assert.That(client.EntMan.GetComponent<TransformComponent>(clientOther).LocalPosition,
                Is.EqualTo(new Vector2(4f, 1f)));
            Assert.That(client.EntMan.GetComponent<MetaDataComponent>(clientBroken).EntityName, Is.EqualTo("name 4"));
            Assert.That(client.EntMan.HasComponent<PvsStateErrorTestComponent>(clientBroken),
                "the client removed the component that was left out");
        });

        var errors = log.CaughtLogs.Where(l => l.Level >= LogEventLevel.Error).Select(l => l.RenderMessage()).ToArray();
        Assert.That(errors, Has.Length.EqualTo(1));
        Assert.That(errors[0], Does.Contain(nameof(PvsStateErrorTestComponent)));
    }

    /// <summary>
    /// The state of the session as a whole fails for a few ticks. Nothing is reported as gone, though more is in view
    /// than may enter it in one tick. What did leave during those ticks is reported once a state is built again.
    /// </summary>
    [Test]
    public async Task FailedSessionStateReportsNothingAsGone()
    {
        await using var pair = await StartPair(enterBudget: 10);
        var (client, server) = pair;
        var (player, session, others) = await Join(client, server, 40);
        var entMan = server.EntMan;
        var pvs = server.System<PvsSystem>();
        var clientOthers = others.Select(x => client.EntMan.GetEntity(entMan.GetNetEntity(x))).ToArray();

        // Debug builds throw the exception again. With more sessions the job runs in parallel, which catches it.
        var dummies = await server.AddDummySessions(3);
        await server.WaitPost(() =>
        {
            foreach (var dummy in dummies)
            {
                server.PlayerMan.JoinGame(dummy);
            }

            entMan.AddComponent<PvsStateErrorTestComponent>(player).ThrowOnExpand = true;
        });

        for (var i = 0; i < 4; i++)
        {
            await RunTicksSync(server, client, 1);

            if (i == 1)
            {
                await server.WaitPost(() => entMan.System<SharedTransformSystem>()
                    .SetLocalPosition(others[0], new Vector2(500f, 500f)));
            }
        }

        await server.WaitAssertion(() =>
        {
            Assert.That(entMan.GetComponent<PvsStateErrorTestComponent>(player).Expanded, Is.GreaterThanOrEqualTo(3),
                "the handler should have been reached");
            Assert.That(pvs.PlayerData[session].States, Is.Empty);
            Assert.That(pvs.PlayerData[session].PlayerStates, Is.Empty);
            entMan.GetComponent<PvsStateErrorTestComponent>(player).ThrowOnExpand = false;
        });

        await client.WaitAssertion(() =>
        {
            foreach (var uid in clientOthers)
            {
                AssertInView(client, uid);
            }
        });

        for (var i = 0; i < 10; i++)
        {
            await RunTicksSync(server, client, 1);
            await client.WaitAssertion(() =>
            {
                foreach (var uid in clientOthers.Skip(1))
                {
                    AssertInView(client, uid);
                }
            });
        }

        Assert.That(client.EntMan.GetComponent<MetaDataComponent>(clientOthers[0]).Flags & MetaDataFlags.Detached,
            Is.EqualTo(MetaDataFlags.Detached), "the client was never told that this entity left its view");
    }

    /// <summary>
    /// The state fails for longer than the server remembers what it sent. The client then gets a full state, so it doesn't
    /// keep what left its view in between.
    /// </summary>
    [Test]
    public Task LongFailureEndsInAFullState() => TestLongFailure(checkHistory: false);

    /// <summary>
    /// A client that gets no state never acks one. That must not keep the deletion history from being culled.
    /// </summary>
    [Test]
    public Task LongFailureDoesNotHoldTheDeletionHistoryBack() => TestLongFailure(checkHistory: true);

    private async Task TestLongFailure(bool checkHistory)
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var (player, _, others) = await Join(client, server, 50);
        var entMan = server.EntMan;
        var pvs = server.System<PvsSystem>();
        var nets = others.Select(x => entMan.GetNetEntity(x)).ToArray();

        // Debug builds throw the exception again. With more sessions the job runs in parallel, which catches it.
        var dummies = await server.AddDummySessions(3);
        await server.WaitPost(() =>
        {
            foreach (var dummy in dummies)
            {
                server.PlayerMan.JoinGame(dummy);
            }

            entMan.AddComponent<PvsStateErrorTestComponent>(player).ThrowOnExpand = true;
        });

        await RunTicksSync(server, client, 1);
        await server.WaitPost(() => entMan.System<SharedTransformSystem>()
            .SetLocalPosition(others[0], new Vector2(500f, 500f)));

        const int failedTicks = 40;
        for (var i = 1; i <= failedTicks; i++)
        {
            var deleted = others[i];
            await server.WaitPost(() => entMan.DeleteEntity(deleted));
            await RunTicksSync(server, client, 1);
        }

        await server.WaitAssertion(() =>
        {
            if (checkHistory)
                Assert.That(pvs.DeletionHistoryCount, Is.LessThan(failedTicks / 2), "the failing session holds the history back");

            entMan.GetComponent<PvsStateErrorTestComponent>(player).ThrowOnExpand = false;
        });

        await RunTicksSync(server, client, 20);

        await client.WaitAssertion(() =>
        {
            Assert.That(!client.EntMan.TryGetEntityData(nets[0], out _, out var left)
                        || (left.Flags & MetaDataFlags.Detached) != 0,
                "the client was never told that this entity left its view");

            for (var i = 1; i <= failedTicks; i++)
            {
                Assert.That(client.EntMan.TryGetEntity(nets[i], out _), Is.False, $"the client still has deleted entity {i}");
            }

            for (var i = failedTicks + 1; i < nets.Length; i++)
            {
                AssertInView(client, client.EntMan.GetEntity(nets[i]));
            }
        });
    }

    /// <summary>
    /// Every state fails except a full one. The full states that follow must get further apart.
    /// </summary>
    [Test]
    public async Task FailureThatSparesFullStatesIsResyncedLessOften()
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var (player, _, others) = await Join(client, server, 5);
        var entMan = server.EntMan;
        var nets = others.Select(x => entMan.GetNetEntity(x)).ToArray();

        // Debug builds throw the exception again. With more sessions the job runs in parallel, which catches it.
        var dummies = await server.AddDummySessions(3);
        PvsStateErrorTestComponent comp = default!;
        await server.WaitPost(() =>
        {
            foreach (var dummy in dummies)
            {
                server.PlayerMan.JoinGame(dummy);
            }

            comp = entMan.AddComponent<PvsStateErrorTestComponent>(player);
            comp.ThrowOnDelta = true;
        });

        await RunTicksSync(server, client, 400);
        await server.WaitPost(() => comp.ThrowOnDelta = false);
        Assert.That(comp.FullStates, Is.InRange(2, 7));

        await RunTicksSync(server, client, 20);
        await client.WaitAssertion(() =>
        {
            foreach (var net in nets)
            {
                AssertInView(client, client.EntMan.GetEntity(net));
            }
        });
    }

    /// <summary>
    /// A client can't ack what it wasn't sent, and didn't ask for the full states that follow. Neither counts against it.
    /// </summary>
    [Test]
    public async Task FailedStatesDoNotCountAgainstTheClient([Values] bool onlyDeltas)
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var (player, session, _) = await Join(client, server, 1);
        var entMan = server.EntMan;
        var pvs = server.System<PvsSystem>();
        const float timeout = 2f;

        // Debug builds throw the exception again. With more sessions the job runs in parallel, which catches it.
        var dummies = await server.AddDummySessions(3);
        await server.WaitPost(() =>
        {
            foreach (var dummy in dummies)
            {
                server.PlayerMan.JoinGame(dummy);
            }

            server.ResolveDependency<IConfigurationManager>().SetCVar(CVars.NetPvsAckTimeout, timeout);
            var comp = entMan.AddComponent<PvsStateErrorTestComponent>(player);
            comp.ThrowOnDelta = onlyDeltas;
            comp.ThrowOnExpand = !onlyDeltas;
        });

        // Long enough for several full states, with more than the timeout between them.
        var limit = (int) (timeout * server.Timing.TickRate);
        await RunTicksSync(server, client, limit * 6);
        Assert.That(session.Channel.IsConnected, "disconnected for not acking states it was never sent");
        Assert.That(pvs.PlayerData[session].FullStates, Is.Zero, "the server's own full states count towards the client's limit");

        // Back to normal, the timeout applies again.
        await server.WaitPost(() =>
        {
            var comp = entMan.GetComponent<PvsStateErrorTestComponent>(player);
            comp.ThrowOnDelta = false;
            comp.ThrowOnExpand = false;
        });
        await RunTicksSync(server, client, 20);
        Assert.That(session.Channel.IsConnected);
        await server.WaitRunTicks(limit + 10);
        Assert.That(session.Channel.IsConnected, Is.False, "a client that stopped acking is still connected");
    }

    /// <summary>
    /// A grid drops out of the force-send list in the tick that a state fails. It is only sent once more then, for the
    /// leave job to see it, so that has to happen again in the next state.
    /// </summary>
    [Test]
    public async Task GridDroppedInAFailedTickStillLeaves([Values] bool perSession)
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        await server.WaitPost(() =>
        {
            var cfg = server.ResolveDependency<IConfigurationManager>();
            cfg.SetCVar(CVars.NetPvsForceDelta, true);
            cfg.SetCVar(CVars.NetPvsSessionForceDelta, true);
            cfg.SetCVar(CVars.NetPvsRootLinger, 0f);
        });

        var (player, session, _) = await Join(client, server, 1);
        var dummies = await server.AddDummySessions(3);
        var entMan = server.EntMan;
        var overrides = server.System<Robust.Server.GameStates.PvsOverrideSystem>();

        EntityUid grid = default;
        await server.WaitPost(() =>
        {
            foreach (var dummy in dummies)
            {
                server.PlayerMan.JoinGame(dummy);
            }

            // Too far away to be seen through a chunk.
            var maps = server.System<SharedMapSystem>();
            var ent = maps.CreateGridEntity(entMan.GetComponent<TransformComponent>(player).MapUid!.Value);
            maps.SetTile(ent, Vector2i.Zero, new Tile(1));
            entMan.System<SharedTransformSystem>().SetWorldPosition(ent, new Vector2(500f, 500f));
            grid = ent;

            if (perSession)
            {
                overrides.SetRangeLimited(grid, true);
                overrides.AddForceSend(grid, session);
            }

            entMan.AddComponent<PvsStateErrorTestComponent>(player);
        });

        await RunTicksSync(server, client, 40);
        var net = entMan.GetNetEntity(grid);
        Assert.That(client.EntMan.TryGetEntity(net, out _), "precondition");

        await server.WaitPost(() =>
        {
            entMan.GetComponent<PvsStateErrorTestComponent>(player).ThrowOnExpand = true;
            if (perSession)
                overrides.RemoveForceSend(grid, session);
            else
                overrides.SetRangeLimited(grid, true);
        });
        await RunTicksSync(server, client, 1);
        await server.WaitPost(() => entMan.GetComponent<PvsStateErrorTestComponent>(player).ThrowOnExpand = false);
        await RunTicksSync(server, client, 20);

        Assert.That(client.EntMan.TryGetEntity(net, out _), Is.False, "the client keeps a grid that was dropped");
    }

    private static void AssertInView(ClientIntegrationInstance client, EntityUid uid)
    {
        var meta = client.EntMan.GetComponent<MetaDataComponent>(uid);
        var states = (ClientGameStateManager) client.ResolveDependency<IClientGameStateManager>();
        Assert.That(meta.Flags & MetaDataFlags.Detached, Is.EqualTo(MetaDataFlags.None), $"{uid} left view");
        Assert.That(states.IsQueuedForDetach(meta.NetEntity), Is.False, $"{uid} is about to leave view");
    }

    private Task<ConnectedIntegrationPair> StartPair(int enterBudget = 200)
    {
        // The errors are logged on purpose; these tests are about what the client still gets.
        var serverOptions = new ServerIntegrationOptions { Pool = false, FailureLogLevel = LogLevel.Fatal };
        serverOptions.CVarOverrides[CVars.NetPVS.Name] = "true";
        var clientOptions = new ClientIntegrationOptions { Pool = false };
        clientOptions.CVarOverrides[CVars.NetPVSEntityEnterBudget.Name] = enterBudget.ToString();
        return StartConnectedPair(serverOptions, clientOptions);
    }

    /// <summary>A player with other entities around it, all in view.</summary>
    private async Task<(EntityUid Player, ICommonSession Session, EntityUid[] Others)> Join(
        ClientIntegrationInstance client,
        ServerIntegrationInstance server,
        int count)
    {
        await RunTicksSync(server, client, 10);

        EntityUid player = default;
        ICommonSession session = default!;
        var others = new List<EntityUid>();
        await server.WaitPost(() =>
        {
            var map = server.System<SharedMapSystem>().CreateMap();
            player = server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, default));
            for (var i = 0; i < count; i++)
            {
                others.Add(server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, 1f, 1f)));
            }

            session = server.PlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, player);
            server.PlayerMan.JoinGame(session);
        });

        await RunTicksSync(server, client, 20);
        await client.WaitAssertion(() =>
        {
            foreach (var uid in others)
            {
                AssertInView(client, client.EntMan.GetEntity(server.EntMan.GetNetEntity(uid)));
            }
        });

        return (player, session, others.ToArray());
    }
}

public enum PvsStateErrorStage : byte
{
    GetState,
    GetStateAttempt,
}

[RegisterComponent, NetworkedComponent]
public sealed partial class PvsStateErrorTestComponent : Component
{
    public PvsStateErrorStage? ThrowOn;
    public bool ThrowOnExpand;
    public bool ThrowOnDelta;
    public int FullStates;
    public int Expanded;

    public override bool SessionSpecific => true;
}

public sealed partial class PvsStateErrorTestSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<PvsStateErrorTestComponent, ComponentGetState>(OnGetState);
        SubscribeLocalEvent<PvsStateErrorTestComponent, ComponentGetStateAttemptEvent>(OnGetStateAttempt);
        SubscribeLocalEvent<PvsStateErrorTestComponent, ExpandPvsEvent>(OnExpand);
    }

    private void OnGetState(Entity<PvsStateErrorTestComponent> ent, ref ComponentGetState args)
    {
        if (ent.Comp.ThrowOn == PvsStateErrorStage.GetState)
            throw new InvalidOperationException("Test exception while getting a state");
    }

    private void OnGetStateAttempt(Entity<PvsStateErrorTestComponent> ent, ref ComponentGetStateAttemptEvent args)
    {
        if (ent.Comp.ThrowOn == PvsStateErrorStage.GetStateAttempt)
            throw new InvalidOperationException("Test exception while asking whether to get a state");
    }

    private void OnExpand(Entity<PvsStateErrorTestComponent> ent, ref ExpandPvsEvent args)
    {
        ent.Comp.Expanded++;
        var full = EntityManager.System<PvsSystem>().PlayerData[args.Session].RequestedFull;
        if (full)
            ent.Comp.FullStates++;

        if (ent.Comp.ThrowOnExpand || ent.Comp.ThrowOnDelta && !full)
            throw new InvalidOperationException("Test exception while building a session's state");
    }
}
