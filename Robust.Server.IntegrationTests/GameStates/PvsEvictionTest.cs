using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Client.GameStates;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Wolfgate: the server evicts entities a client has held out of view for too long, and sends them as new when
/// they come back. See PvsSystem.Evict.cs.
/// </summary>
public sealed class PvsEvictionTest : RobustIntegrationTest
{
#if DEBUG
    [Test]
    public async Task EvictsLongUnseenEntityAndResendsItInFull()
    {
        await using var pair = await StartConnectedPair();
        var (client, server) = pair;

        var sEntMan = server.ResolveDependency<IEntityManager>();
        var confMan = server.ResolveDependency<IConfigurationManager>();
        var sPlayerMan = server.ResolveDependency<ISharedPlayerManager>();
        var xforms = sEntMan.System<SharedTransformSystem>();
        var stateMan = (ClientGameStateManager) client.ResolveDependency<IClientGameStateManager>();
        var cEntMan = client.ResolveDependency<IEntityManager>();

        // Evict after 10 ticks out of view, sweeping every tick.
        var tickRate = server.Timing.TickRate;
        server.Post(() =>
        {
            confMan.SetCVar(CVars.NetPVS, true);
            confMan.SetCVar(CVars.NetPvsEvictSeconds, 10f / tickRate);
            confMan.SetCVar(CVars.NetPvsEvictInterval, 1f / tickRate);
        });

        var fullStates = 0;
        stateMan.GameStateApplied += args =>
        {
            if (args.AppliedState.FromSequence == GameTick.Zero)
                fullStates++;
        };

        await RunTicksSync(server, client, 10);

        EntityUid map = default;
        NetEntity player = default;
        NetEntity entity = default;
        EntityCoordinates coords = default;
        await server.WaitPost(() =>
        {
            map = server.System<SharedMapSystem>().CreateMap();
            coords = new(map, default);

            var playerUid = sEntMan.SpawnEntity(null, coords);
            var entUid = sEntMan.SpawnEntity(null, coords);
            entity = sEntMan.GetNetEntity(entUid);
            player = sEntMan.GetNetEntity(playerUid);

            var session = sPlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, playerUid);
            sPlayerMan.JoinGame(session);
        });

        await RunTicksSync(server, client, 10);
        var initialFullStates = fullStates;

        MetaDataComponent? meta = default!;
        await client.WaitPost(() =>
        {
            Assert.That(cEntMan.TryGetEntityData(entity, out _, out meta));
            Assert.That(meta!.Flags & MetaDataFlags.Detached, Is.EqualTo(MetaDataFlags.None));
        });

        // Walk out of range: the client detaches the entity but keeps it.
        var farAway = new EntityCoordinates(map, new Vector2(100, 100));
        await server.WaitPost(() => xforms.SetCoordinates(sEntMan.GetEntity(player), farAway));
        await RunTicksSync(server, client, 5);
        Assert.That(meta!.Flags & MetaDataFlags.Detached, Is.EqualTo(MetaDataFlags.Detached));
        Assert.That(cEntMan.TryGetEntity(entity, out _), Is.True);

        // Stay away past the eviction age: the server tells the client to delete its copy.
        await RunTicksSync(server, client, 30);
        Assert.That(cEntMan.TryGetEntity(entity, out _), Is.False, "client still holds the evicted entity");
        Assert.That(sEntMan.TryGetEntity(entity, out _), Is.True, "server deleted the entity itself");

        // Come back: the entity arrives as a new entity, with no full-state request.
        await server.WaitPost(() => xforms.SetCoordinates(sEntMan.GetEntity(player), coords));
        await RunTicksSync(server, client, 10);

        await client.WaitPost(() =>
        {
            Assert.That(cEntMan.TryGetEntityData(entity, out _, out meta));
            Assert.That(meta!.Flags & MetaDataFlags.Detached, Is.EqualTo(MetaDataFlags.None));
            Assert.That(stateMan.IsQueuedForDetach(entity), Is.False);
        });

        Assert.That(fullStates, Is.EqualTo(initialFullStates), "client requested a full state");
    }

    /// <summary>
    /// A sweep that evicts an entity takes what the client holds under it in the same state, even when the sweep only
    /// scans one slot at a time, so no child is left to come back while its parent is held back.
    /// </summary>
    [Test]
    public async Task SweepEvictsAChildWithItsParent()
    {
        // A small table, so a one-slot-per-tick sweep goes round it in a few hundred ticks.
        var serverOptions = new ServerIntegrationOptions();
        serverOptions.CVarOverrides[CVars.NetPvsEntityInitial.Name] = "256";
        await using var pair = await StartConnectedPair(serverOptions);
        var (client, server) = pair;

        var sEntMan = server.ResolveDependency<IEntityManager>();
        var confMan = server.ResolveDependency<IConfigurationManager>();
        var sPlayerMan = server.ResolveDependency<ISharedPlayerManager>();
        var xforms = sEntMan.System<SharedTransformSystem>();
        var stateMan = (ClientGameStateManager) client.ResolveDependency<IClientGameStateManager>();
        var cEntMan = client.ResolveDependency<IEntityManager>();

        var tickRate = server.Timing.TickRate;
        server.Post(() =>
        {
            confMan.SetCVar(CVars.NetPVS, true);
            confMan.SetCVar(CVars.NetPvsEvictSeconds, 10f / tickRate);
            confMan.SetCVar(CVars.NetPvsEvictInterval, 1f / tickRate);
            confMan.SetCVar(CVars.NetPvsEvictScan, 1);
        });

        var fullStates = 0;
        stateMan.GameStateApplied += args =>
        {
            if (args.AppliedState.FromSequence == GameTick.Zero)
                fullStates++;
        };

        await RunTicksSync(server, client, 10);

        EntityUid map = default;
        NetEntity player = default;
        NetEntity parent = default;
        NetEntity child = default;
        EntityCoordinates coords = default;
        await server.WaitPost(() =>
        {
            map = server.System<SharedMapSystem>().CreateMap();
            coords = new(map, default);

            var playerUid = sEntMan.SpawnEntity(null, coords);
            var parentUid = sEntMan.SpawnEntity(null, coords);
            var childUid = sEntMan.SpawnEntity(null, new EntityCoordinates(parentUid, default));
            player = sEntMan.GetNetEntity(playerUid);
            parent = sEntMan.GetNetEntity(parentUid);
            child = sEntMan.GetNetEntity(childUid);

            var session = sPlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, playerUid);
            sPlayerMan.JoinGame(session);
        });

        await RunTicksSync(server, client, 10);
        var initialFullStates = fullStates;
        Assert.That(cEntMan.TryGetEntity(child, out _), Is.True);

        var farAway = new EntityCoordinates(map, new Vector2(100, 100));
        await server.WaitPost(() => xforms.SetCoordinates(sEntMan.GetEntity(player), farAway));

        // Step until the parent leaves the client; the child must leave in the same state.
        var parentGone = false;
        for (var i = 0; i < 800 && !parentGone; i++)
        {
            await RunTicksSync(server, client, 1);
            parentGone = !cEntMan.TryGetEntity(parent, out _);
        }

        Assert.That(parentGone, "the parent was never evicted");
        Assert.That(cEntMan.TryGetEntity(child, out _), Is.False, "the child outlived its evicted parent");

        // Both come back as new, the child under its parent.
        await server.WaitPost(() => xforms.SetCoordinates(sEntMan.GetEntity(player), coords));
        await RunTicksSync(server, client, 10);

        await client.WaitPost(() =>
        {
            Assert.That(cEntMan.TryGetEntityData(child, out var childUid, out var meta));
            Assert.That(meta!.Flags & MetaDataFlags.Detached, Is.EqualTo(MetaDataFlags.None));
            Assert.That(cEntMan.GetComponent<TransformComponent>(childUid!.Value).ParentUid,
                Is.EqualTo(cEntMan.GetEntity(parent)));
        });

        Assert.That(fullStates, Is.EqualTo(initialFullStates), "client requested a full state");
    }
#endif
}
