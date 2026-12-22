using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.GameStates;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Network.Messages;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: a client that keeps requesting a full state from the same tick, as a frozen one does, is disconnected once
/// it passes net.pvs_full_state_repeat_limit. Requests from changing ticks, or a burst within the repeat interval, are
/// left alone. The requests are sent raw: the stock client puts its last applied tick in them.
/// </summary>
public sealed class PvsFullStateGuardTest : RobustIntegrationTest
{
    [Test]
    public async Task RepeatedSameTickRequestsDisconnect()
    {
        await using var pair = await Start(interval: "0");
        var (client, server) = pair;
        var clientNet = client.ResolveDependency<IClientNetManager>();

        for (var i = 0; i < 3; i++)
        {
            await Request(client, clientNet, 5);
            await RunTicksSync(server, client, 3);
        }

        await RunTicksSync(server, client, 10);
        Assert.That(clientNet.IsConnected, Is.False, "a client stuck on one full-state tick was not disconnected");
    }

    [Test]
    public async Task RequestsFromChangingTicksStayConnected()
    {
        await using var pair = await Start(interval: "0");
        var (client, server) = pair;
        var clientNet = client.ResolveDependency<IClientNetManager>();

        for (var i = 0; i < 4; i++)
        {
            await Request(client, clientNet, (uint) (5 + i));
            await RunTicksSync(server, client, 3);
        }

        await RunTicksSync(server, client, 10);
        Assert.That(clientNet.IsConnected, Is.True);
    }

    [Test]
    public async Task BurstWithinIntervalCountsOnce()
    {
        await using var pair = await Start(interval: "600");
        var (client, server) = pair;
        var clientNet = client.ResolveDependency<IClientNetManager>();

        for (var i = 0; i < 5; i++)
        {
            await Request(client, clientNet, 5);
        }

        await RunTicksSync(server, client, 10);
        Assert.That(clientNet.IsConnected, Is.True);
    }

    /// <summary>
    /// Lupine: full states count whatever tick they were asked from. The server builds one a second at most, so this
    /// takes a few seconds.
    /// </summary>
    [Test]
    [TestCase(2, 2)]
    [TestCase(10, 4)]
    public async Task FullStatesFromAnyTickAreLimited(int limit, int built)
    {
        await using var pair = await Start(interval: "0", limit: limit);
        var (client, server) = pair;
        var clientNet = client.ResolveDependency<IClientNetManager>();

        for (var i = 0; i < 4; i++)
        {
            await Request(client, clientNet, (uint) (5 + i));
            await RunTicksSync(server, client, 10);
            await Task.Delay(1100);
        }

        await RunTicksSync(server, client, 5);
        Assert.That(clientNet.IsConnected, "asking often is no reason to be disconnected");
        Assert.That(server.System<PvsSystem>().PlayerData.Values.Single().FullStates, Is.EqualTo(built));
    }

    private static async Task Request(ClientIntegrationInstance client, IClientNetManager clientNet, uint tick)
    {
        await client.WaitPost(() => clientNet.ClientSendMessage(new MsgStateRequestFull
        {
            Tick = new GameTick(tick),
            MissingEntity = NetEntity.Invalid,
        }));
    }

    private async Task<ConnectedIntegrationPair> Start(string interval, int limit = 20)
    {
        var serverOptions = new ServerIntegrationOptions { Pool = false };
        serverOptions.CVarOverrides[CVars.NetPvsFullStateRepeatLimit.Name] = "2";
        serverOptions.CVarOverrides[CVars.NetPvsFullStateRepeatInterval.Name] = interval;
        serverOptions.CVarOverrides[CVars.NetPvsFullStateLimit.Name] = limit.ToString();
        var pair = await StartConnectedPair(serverOptions, new ClientIntegrationOptions { Pool = false });
        var (client, server) = pair;

        var sEntMan = server.ResolveDependency<IEntityManager>();
        var sPlayerMan = server.ResolveDependency<ISharedPlayerManager>();
        var confMan = server.ResolveDependency<IConfigurationManager>();

        server.Post(() => confMan.SetCVar(CVars.NetPVS, true));
        await RunTicksSync(server, client, 10);

        await server.WaitPost(() =>
        {
            var map = server.System<SharedMapSystem>().CreateMap();
            var player = sEntMan.SpawnEntity(null, new EntityCoordinates(map, default));
            var session = sPlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, player);
            sPlayerMan.JoinGame(session);
        });

        await RunTicksSync(server, client, 10);
        return pair;
    }
}
