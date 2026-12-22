using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.GameStates;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: upstream's per-client deletions together with our evictions, and the cap on unacked entering entities
/// together with our reliable states.
/// </summary>
public sealed class PvsClientDeletionsTest : RobustIntegrationTest
{
    /// <summary>
    /// A client is told of a deletion only if it holds the entity: not one it never saw, and not one already evicted
    /// from it.
    /// </summary>
    [Test]
    public async Task OnlyHeldEntitiesAreListed()
    {
        await using var pair = await StartConnectedPair();
        var (client, server) = pair;
        var (sEntMan, cEntMan) = (server.EntMan, client.EntMan);
        var xforms = server.System<SharedTransformSystem>();

        server.Post(() =>
        {
            server.CfgMan.SetCVar(CVars.NetPVS, true);
            server.CfgMan.SetCVar(CVars.NetPvsEvictSeconds, 0f);
            server.CfgMan.SetCVar(CVars.NetPvsEvictInterval, 1f / server.Timing.TickRate);
        });

        await RunTicksSync(server, client, 10);

        EntityUid player = default, leftBehind = default, held = default, unseen = default;
        ICommonSession session = default!;
        var farAway = new Vector2(100, 100);
        await server.WaitPost(() =>
        {
            var map = server.System<SharedMapSystem>().CreateMap();
            player = sEntMan.SpawnEntity(null, new EntityCoordinates(map, default));
            leftBehind = sEntMan.SpawnEntity(null, new EntityCoordinates(map, default));
            held = sEntMan.SpawnEntity(null, new EntityCoordinates(map, farAway));
            unseen = sEntMan.SpawnEntity(null, new EntityCoordinates(map, -farAway));

            session = server.PlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, player);
            server.PlayerMan.JoinGame(session);
        });

        await RunTicksSync(server, client, 10);
        var netLeft = sEntMan.GetNetEntity(leftBehind);
        var netHeld = sEntMan.GetNetEntity(held);
        Assert.That(cEntMan.TryGetEntity(netLeft, out _), Is.True);

        // Leave one entity behind long enough for it to be evicted, and see the other.
        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(CVars.NetPvsEvictSeconds, 10f / server.Timing.TickRate);
            xforms.SetLocalPosition(player, farAway);
        });
        await RunTicksSync(server, client, 40);
        Assert.That(cEntMan.TryGetEntity(netLeft, out _), Is.False, "the entity left behind was not evicted");
        Assert.That(cEntMan.TryGetEntity(netHeld, out _), Is.True);

        List<NetEntity> listed = new();
        await server.WaitPost(() =>
        {
            sEntMan.DeleteEntity(leftBehind);
            sEntMan.DeleteEntity(held);
            sEntMan.DeleteEntity(unseen);
            listed = server.System<PvsSystem>().PlayerData[session].DeletionHistory.Select(x => x.Entity).ToList();
        });

        Assert.That(listed, Is.EqualTo(new[] { netHeld }));

        await RunTicksSync(server, client, 10);
        Assert.That(cEntMan.TryGetEntity(netHeld, out _), Is.False, "the client kept a deleted entity");
    }

    /// <summary>
    /// A state that went reliably counts as acked, so its entities must not use up net.pvs_unacked_enter_budget in the
    /// next one.
    /// </summary>
    [Test]
    public async Task ReliableStatesDoNotUseUpTheUnackedBudget()
    {
        const int budget = 5;
        const int ticks = 8;

        await using var pair = await StartConnectedPair();
        var (client, server) = pair;
        var sEntMan = server.EntMan;

        await server.WaitPost(() =>
        {
            server.CfgMan.SetCVar(CVars.NetPVS, true);
            server.CfgMan.SetCVar(CVars.NetForceAckThreshold, 0); // every state is sent reliably
            server.CfgMan.SetCVar(CVars.NetPvsUnackedEnterBudget, budget);
        });

        await RunTicksSync(server, client, 10);

        EntityUid map = default;
        ICommonSession session = default!;
        await server.WaitPost(() =>
        {
            map = server.System<SharedMapSystem>().CreateMap();
            var player = sEntMan.SpawnEntity(null, new EntityCoordinates(map, default));
            session = server.PlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, player);
            server.PlayerMan.JoinGame(session);
        });
        await RunTicksSync(server, client, 10);

        var spawned = new List<EntityUid>();
        await server.WaitPost(() =>
        {
            for (var i = 0; i < 100; i++)
            {
                spawned.Add(sEntMan.SpawnEntity(null, new EntityCoordinates(map, default)));
            }
        });

        await RunTicksSync(server, client, ticks);

        var data = server.System<PvsSystem>().PlayerData[session];
        var sent = spawned.Count(x =>
            data.DataMemory.GetRef(sEntMan.GetComponent<MetaDataComponent>(x).PvsData.Index).LastSeen != GameTick.Zero);
        Assert.That(sent, Is.GreaterThanOrEqualTo(budget * (ticks - 2)));
    }
}
