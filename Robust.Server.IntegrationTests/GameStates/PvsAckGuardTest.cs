using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.GameStates;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Enums;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Player;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: a client that acks no state for net.pvs_ack_timeout of the server's ticks is disconnected. Its first ack may
/// take longer, and time without being sent any state doesn't count.
/// </summary>
public sealed class PvsAckGuardTest : RobustIntegrationTest
{
    private const int TickRate = 30;
    private const int Limit = 2 * TickRate;

    [Test]
    public async Task ClientThatStopsAckingIsDisconnected()
    {
        await using var pair = await Start();
        var (client, server) = pair;
        await JoinGame(server);
        await RunTicksSync(server, client, 20);

        await server.WaitRunTicks(Limit - 10);
        await AssertConnected(server, true, "disconnected before the limit");

        // The client comes back in time, so the wait starts over.
        await RunTicksSync(server, client, 20);
        await server.WaitRunTicks(Limit - 10);
        await AssertConnected(server, true, "an ack didn't start the wait over");

        await server.WaitRunTicks(20);
        await AssertConnected(server, false, "a client that stopped acking is still connected");
    }

    [Test]
    public async Task FirstAckMayTakeLonger()
    {
        await using var pair = await Start();
        var server = pair.Server;
        await JoinGame(server);

        await server.WaitRunTicks(Limit * (int) PvsSystem.FirstAckFactor - 10);
        await AssertConnected(server, true, "disconnected while still loading");

        await server.WaitRunTicks(20);
        await AssertConnected(server, false, "a client that never acked is still connected");
    }

    /// <summary>A client that took longer than the usual limit over its first ack is not disconnected as it arrives.</summary>
    [Test]
    public async Task LateFirstAckIsAccepted()
    {
        await using var pair = await Start();
        var (client, server) = pair;
        await JoinGame(server);

        await server.WaitRunTicks(Limit * 2);
        await RunTicksSync(server, client, 1);
        await server.WaitRunTicks(5);
        await AssertConnected(server, true, "disconnected as its first ack arrived");

        await server.WaitRunTicks(Limit + 5);
        await AssertConnected(server, false, "the usual limit doesn't apply after the first ack");
    }

    [Test]
    public async Task TimeWithoutStatesDoesNotCount()
    {
        await using var pair = await Start();
        var (client, server) = pair;
        var session = await JoinGame(server);
        await RunTicksSync(server, client, 20);

        await server.WaitPost(() => server.PlayerMan.SetStatus(session, SessionStatus.Connecting));
        await server.WaitRunTicks(Limit * 5);
        await server.WaitPost(() => server.PlayerMan.JoinGame(session));
        await server.WaitRunTicks(Limit - 10);
        await AssertConnected(server, true, "time without states counted as time without acks");
    }

    [Test]
    public async Task ZeroTurnsItOff()
    {
        await using var pair = await Start(0);
        var (client, server) = pair;
        await JoinGame(server);
        await RunTicksSync(server, client, 20);
        await server.WaitRunTicks(Limit * 4);
        await AssertConnected(server, true, "disconnected with the limit off");
    }

    private static async Task AssertConnected(ServerIntegrationInstance server, bool connected, string failure)
    {
        await server.WaitRunTicks(1);
        Assert.That(server.ResolveDependency<IServerNetManager>().ChannelCount, Is.EqualTo(connected ? 1 : 0), failure);
    }

    private static async Task<ICommonSession> JoinGame(ServerIntegrationInstance server)
    {
        ICommonSession session = default!;
        await server.WaitPost(() =>
        {
            var map = server.System<SharedMapSystem>().CreateMap();
            var player = server.EntMan.SpawnEntity(null, new EntityCoordinates(map, default));
            session = server.PlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, player);
            server.PlayerMan.JoinGame(session);
        });

        return session;
    }

    private async Task<ConnectedIntegrationPair> Start(float timeout = 2)
    {
        var serverOptions = new ServerIntegrationOptions { Pool = false };
        serverOptions.CVarOverrides[CVars.NetPVS.Name] = "true";
        serverOptions.CVarOverrides[CVars.NetTickrate.Name] = TickRate.ToString();
        var pair = await StartConnectedPair(serverOptions, new ClientIntegrationOptions { Pool = false });
        var (client, server) = pair;

        // Off in tests unless set here; see RobustIntegrationTest.
        await server.WaitPost(() =>
            server.ResolveDependency<IConfigurationManager>().SetCVar(CVars.NetPvsAckTimeout, timeout));
        await RunTicksSync(server, client, 10);
        return pair;
    }
}
