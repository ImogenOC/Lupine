using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.GameStates;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;
using Robust.Shared.Map;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: a session whose view can't be gathered doesn't take away the view of the one gathered along with it.
/// </summary>
public sealed class PvsGatherErrorTest : RobustIntegrationTest
{
    [Test]
    public async Task OtherSessionKeepsItsView()
    {
        var serverOptions = new ServerIntegrationOptions { Pool = false, FailureLogLevel = LogLevel.Fatal };
        serverOptions.CVarOverrides[CVars.NetPVS.Name] = "true";
        serverOptions.CVarOverrides[CVars.NetPvsParallelGather.Name] = "true";
        await using var pair = await StartConnectedPair(serverOptions, new ClientIntegrationOptions { Pool = false });
        var (client, server) = pair;
        var second = StartClient(new ClientIntegrationOptions { Pool = false });
        await ConnectClient(server, second);
        await RunTicksSync(server, client, 5);
        await second.WaitRunTicks(5);
        await server.WaitRunTicks(1);

        var pvs = server.System<PvsSystem>();
        await server.WaitPost(() =>
        {
            var map = server.System<SharedMapSystem>().CreateMap();
            server.EntMan.SpawnEntity(null, new EntityCoordinates(map, 1, 1));
            foreach (var session in server.PlayerMan.Sessions)
            {
                var player = server.EntMan.SpawnEntity(null, new EntityCoordinates(map, default));
                server.PlayerMan.SetAttachedEntity(session, player);
                server.PlayerMan.JoinGame(session);
            }
        });
        await server.WaitRunTicks(5);

        var sessions = server.PlayerMan.Sessions.ToArray();
        Assert.That(sessions, Has.Length.EqualTo(2));
        foreach (var session in sessions)
        {
            Assert.That(pvs.PlayerData[session].Viewers, Has.Length.EqualTo(1));
        }

        var inView = InView(server, pvs.PlayerData[sessions[1]]);
        Assert.That(inView, Is.GreaterThanOrEqualTo(3), "both players and the entity next to them");

        // The first session of the pair is the one whose failure ended the batch.
        await server.WaitPost(() =>
        {
            var deleted = server.EntMan.Spawn();
            server.EntMan.DeleteEntity(deleted);
            sessions[0].ViewSubscriptions.Add(deleted);
        });
        await server.WaitRunTicks(1);

        Assert.That(pvs.PlayerData[sessions[0]].Viewers, Is.Empty);
        Assert.That(InView(server, pvs.PlayerData[sessions[1]]), Is.EqualTo(inView));

        await server.WaitPost(() => sessions[0].ViewSubscriptions.Clear());
        await server.WaitRunTicks(2);
        Assert.That(InView(server, pvs.PlayerData[sessions[0]]), Is.EqualTo(inView), "the view never came back");
    }

    /// <summary>Entities in the last state that was built for a session.</summary>
    private static int InView(ServerIntegrationInstance server, PvsSession session)
    {
        var tick = server.Timing.CurTick;
        return session.PreviouslySent.TryGetValue(tick, out var sent) || session.PreviouslySent.TryGetValue(tick - 1, out sent)
            ? sent.Count
            : 0;
    }
}
