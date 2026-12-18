using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.GameStates;
using Robust.Server.Network;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: how far a client trails is measured from its own acks, which a reliable send doesn't move, and connections
/// are sampled for their ping and resends.
/// </summary>
public sealed class ClientLagMetricsTest : RobustIntegrationTest
{
    [Test]
    public async Task ReliableSendsDoNotCountAsClientAcks()
    {
        var serverOptions = new ServerIntegrationOptions { Pool = false };
        serverOptions.CVarOverrides[CVars.NetPVS.Name] = "true";
        serverOptions.CVarOverrides[CVars.NetPvsReliableSize.Name] = "0";
        serverOptions.CVarOverrides[CVars.NetForceAckThreshold.Name] = "40";

        await using var pair = await StartConnectedPair(serverOptions, new ClientIntegrationOptions { Pool = false });
        var (client, server) = pair;
        await RunTicksSync(server, client, 10);

        ICommonSession session = default!;
        await server.WaitPost(() =>
        {
            var map = server.System<SharedMapSystem>().CreateMap();
            var player = server.EntMan.SpawnEntity(null, new EntityCoordinates(map, default));
            session = server.PlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, player);
            server.PlayerMan.JoinGame(session);
        });

        await RunTicksSync(server, client, 20);
        var data = server.System<PvsSystem>().PlayerData[session];
        var acked = data.LastClientAck;
        Assert.That(server.Timing.CurTick.Value - acked.Value, Is.LessThan(15), "the client should be acking");

        // No client ticks, so no acks: a forced reliable state goes out, and only the server's own count moves.
        var samples = PvsSystem.ClientAckAgeSamples;
        await server.WaitRunTicks(50);
        Assert.Multiple(() =>
        {
            Assert.That(data.LastReceivedAck.Value, Is.GreaterThan(acked.Value + 35));
            Assert.That(server.Timing.CurTick.Value - data.LastClientAck.Value, Is.GreaterThanOrEqualTo(45));
            Assert.That(PvsSystem.ClientAckAgeSamples, Is.GreaterThanOrEqualTo(samples + 45),
                "a client that stopped acking should still be counted each tick");
        });
    }

    [Test]
    public async Task EveryConnectionIsSampled()
    {
        await using var pair = await StartConnectedPair();
        var (client, server) = pair;
        await RunTicksSync(server, client, 5);

        await server.WaitAssertion(() =>
            Assert.That(server.System<ConnectionMetricsSystem>().Sample(), Is.EqualTo(1)));
    }

    [Test]
    public void ResentShare()
    {
        Assert.Multiple(() =>
        {
            Assert.That(ConnectionMetricsSystem.Share((100, 10), (300, 20)), Is.EqualTo(0.05));
            Assert.That(ConnectionMetricsSystem.Share((100, 10), (110, 20)), Is.Null, "too few messages to say");
            Assert.That(ConnectionMetricsSystem.Share((0, 0), (20, 30)), Is.EqualTo(1));
        });
    }
}
