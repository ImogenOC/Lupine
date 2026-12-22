using System.Linq;
using NUnit.Framework;
using Robust.Shared;
using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Log;
using Robust.Shared.Map;
using Robust.Shared.Serialization.Manager.Attributes;
using Robust.Shared.Timing;
using Robust.Shared.ViewVariables;

namespace Robust.UnitTesting.Shared.GameState;

/// <summary>
/// Lupine: a component left out of a state because its handler threw still gets to the client in full. The client acks
/// the state it was missing from, so a later delta wouldn't have the change.
/// </summary>
internal sealed class ComponentStateErrorTest : RobustIntegrationTest
{
    /// <summary>
    /// A change that couldn't be sent for some ticks, followed by a change to another field.
    /// </summary>
    [Test]
    public async Task ChangeMissedByAThrowIsSentAgain([Values(1, 5)] int ticks)
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var uid = await Setup(client, server);
        ComponentStateErrorTestComponent comp = default!;
        await server.WaitPost(() => comp = server.EntMan.AddComponent<ComponentStateErrorTestComponent>(uid));
        await RunTicksSync(server, client, 10);
        Assert.That(GetClientComp(client, server, uid)?.Broken, Is.EqualTo(1), "precondition");

        await server.WaitPost(() =>
        {
            comp.Broken = 10;
            comp.Throw = true;
            server.EntMan.DirtyField(uid, comp, nameof(comp.Broken));
        });
        await RunTicksSync(server, client, ticks);
        await server.WaitPost(() => comp.Throw = false);
        await RunTicksSync(server, client, 20);

        await server.WaitPost(() =>
        {
            comp.Other = 20;
            server.EntMan.DirtyField(uid, comp, nameof(comp.Other));
        });
        await RunTicksSync(server, client, 10);

        await client.WaitAssertion(() =>
        {
            Assert.That(GetClientComp(client, server, uid)?.Other, Is.EqualTo(20));
            Assert.That(GetClientComp(client, server, uid)?.Broken, Is.EqualTo(10), "the client never got the missed change");
        });
    }

    /// <summary>
    /// The component is new to a client that has its entity already.
    /// </summary>
    [Test]
    public async Task NewComponentMissedByAThrowIsSentAgain()
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var uid = await Setup(client, server);

        ComponentStateErrorTestComponent comp = default!;
        await server.WaitPost(() =>
        {
            comp = server.EntMan.AddComponent<ComponentStateErrorTestComponent>(uid);
            comp.Broken = 10;
            comp.Throw = true;
        });
        await RunTicksSync(server, client, 1);
        await server.WaitPost(() => comp.Throw = false);
        await RunTicksSync(server, client, 10);

        await client.WaitAssertion(() =>
            Assert.That(GetClientComp(client, server, uid)?.Broken, Is.EqualTo(10), "the client never got the component"));
    }

    /// <summary>
    /// A handler that always throws is not asked again every tick.
    /// </summary>
    [Test]
    public async Task ComponentThatKeepsFailingIsTriedLessOften()
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var uid = await Setup(client, server);

        ComponentStateErrorTestComponent comp = default!;
        await server.WaitPost(() =>
        {
            comp = server.EntMan.AddComponent<ComponentStateErrorTestComponent>(uid);
            comp.Throw = true;
        });
        await RunTicksSync(server, client, 100);
        Assert.That(comp.Thrown, Is.InRange(3, 40));
    }

    /// <summary>
    /// A handler that only throws for deltas makes every full state work. Those must not start the wait over, or the
    /// component is sent whole every few ticks for ever.
    /// </summary>
    [Test]
    public async Task ComponentThatOnlyFailsDeltasIsSentWholeLessOften()
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var uid = await Setup(client, server);

        DeltaStateErrorTestComponent comp = default!;
        await server.WaitPost(() => comp = server.EntMan.AddComponent<DeltaStateErrorTestComponent>(uid));
        for (var i = 0; i < 150; i++)
        {
            await server.WaitPost(() => server.EntMan.Dirty(uid, comp));
            await RunTicksSync(server, client, 1);
        }

        Assert.That(comp.SentWhole, Has.Count.InRange(3, 12));
    }

    private Task<ConnectedIntegrationPair> StartPair()
    {
        // The errors are logged on purpose; these tests are about what the client still gets.
        var serverOptions = new ServerIntegrationOptions { Pool = false, FailureLogLevel = LogLevel.Fatal };
        serverOptions.CVarOverrides[CVars.NetPVS.Name] = "true";
        return StartConnectedPair(serverOptions, new ClientIntegrationOptions { Pool = false });
    }

    /// <summary>An entity that the client has in view.</summary>
    private static async Task<EntityUid> Setup(ClientIntegrationInstance client, ServerIntegrationInstance server)
    {
        await RunTicksSync(server, client, 10);

        EntityUid uid = default;
        await server.WaitPost(() =>
        {
            var map = server.System<SharedMapSystem>().CreateMap();
            uid = server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, default));
            var session = server.PlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, default)));
            server.PlayerMan.JoinGame(session);
        });

        await RunTicksSync(server, client, 10);
        Assert.That(client.EntMan.TryGetEntity(server.EntMan.GetNetEntity(uid), out _), "precondition");
        return uid;
    }

    private static ComponentStateErrorTestComponent? GetClientComp(
        ClientIntegrationInstance client,
        ServerIntegrationInstance server,
        EntityUid uid)
    {
        var clientUid = client.EntMan.GetEntity(server.EntMan.GetNetEntity(uid));
        return client.EntMan.GetComponentOrNull<ComponentStateErrorTestComponent>(clientUid);
    }
}

[RegisterComponent, NetworkedComponent, AutoGenerateComponentState(fieldDeltas: true)]
public sealed partial class ComponentStateErrorTestComponent : Component
{
    private int _broken = 1;

    /// <summary>Throws when a state is made from it while <see cref="Throw"/> is set.</summary>
    [ViewVariables, AutoNetworkedField]
    public int Broken
    {
        get
        {
            if (!Throw)
                return _broken;

            Thrown++;
            throw new InvalidOperationException("Test exception while getting a state");
        }
        set => _broken = value;
    }

    [DataField, AutoNetworkedField]
    public int Other = 2;

    public bool Throw;
    public int Thrown;
}

[RegisterComponent, NetworkedComponent]
public sealed partial class DeltaStateErrorTestComponent : Component
{
    /// <summary>The creation ticks it had when a full state was made.</summary>
    public readonly HashSet<GameTick> SentWhole = new();
}

public sealed partial class DeltaStateErrorTestSystem : EntitySystem
{
    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<DeltaStateErrorTestComponent, ComponentGetState>(OnGetState);
    }

    private void OnGetState(Entity<DeltaStateErrorTestComponent> ent, ref ComponentGetState args)
    {
        if (args.FromTick > ent.Comp.CreationTick)
            throw new InvalidOperationException("Test exception while getting a delta state");

        ent.Comp.SentWhole.Add(ent.Comp.CreationTick);
    }
}
