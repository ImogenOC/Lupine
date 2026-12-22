using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Client.GameStates;
using Robust.Server.GameStates;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: sessions gather their visible chunks two to a batch. One that throws must not take the other along.
/// </summary>
public sealed class PvsGatherErrorTest : RobustIntegrationTest
{
    [Test]
    public async Task BrokenViewerDoesNotBlankTheNextSession([Values(0, 1)] int broken)
    {
        // The error is logged on purpose.
        var server = StartServer(new ServerIntegrationOptions { Pool = false, FailureLogLevel = LogLevel.Fatal });
        await server.WaitIdleAsync();
        var sessions = await server.AddDummySessions(2);
        var pvs = server.System<PvsSystem>();

        EntityUid missing = default;
        EntityUid seen = default;
        await server.WaitPost(() =>
        {
            var map = server.System<SharedMapSystem>().CreateMap();
            seen = server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, default));
            foreach (var session in sessions)
            {
                server.PlayerMan.SetAttachedEntity(session, server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, default)));
                server.PlayerMan.JoinGame(session);
            }
        });

        await server.WaitRunTicks(5);
        await server.WaitPost(() =>
        {
            missing = server.EntMan.Spawn();
            server.EntMan.DeleteEntity(missing);
            sessions[broken].ViewSubscriptions.Add(missing);
        });
        await server.WaitRunTicks(5);

        await server.WaitAssertion(() =>
        {
            var index = server.EntMan.GetComponent<MetaDataComponent>(seen).PvsData;
            var data = pvs.PlayerData[sessions[1 - broken]].DataMemory.GetRef(index.Index);
            Assert.That(data.LastSeen.Value, Is.GreaterThanOrEqualTo(server.Timing.CurTick.Value - 1));
            Assert.That(data.LastLeftView, Is.EqualTo(GameTick.Zero));
            sessions[broken].ViewSubscriptions.Remove(missing);
        });
    }

    /// <summary>
    /// The session that threw has no chunks from the viewers after the broken one. Nothing may be reported to it as
    /// having left view.
    /// </summary>
    [Test]
    public async Task FailedGatherReportsNothingAsGone()
    {
        // The error is logged on purpose.
        var serverOptions = new ServerIntegrationOptions { Pool = false, FailureLogLevel = LogLevel.Fatal };
        serverOptions.CVarOverrides[CVars.NetPVS.Name] = "true";
        await using var pair = await StartConnectedPair(serverOptions, new ClientIntegrationOptions { Pool = false });
        var (client, server) = pair;
        await RunTicksSync(server, client, 10);

        ICommonSession session = default!;
        EntityUid seen = default;
        EntityUid broken = default;
        await server.WaitPost(() =>
        {
            var map = server.System<SharedMapSystem>().CreateMap();
            session = server.PlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, default)));
            server.PlayerMan.JoinGame(session);

            // Only the last viewer sees it.
            seen = server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, 500f, 500f));
            broken = server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, default));
            session.ViewSubscriptions.Add(broken);
            session.ViewSubscriptions.Add(server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, 500f, 500f)));
        });

        await RunTicksSync(server, client, 10);
        var states = (ClientGameStateManager) client.ResolveDependency<IClientGameStateManager>();
        var netSeen = server.EntMan.GetNetEntity(seen);
        var meta = client.EntMan.GetComponent<MetaDataComponent>(client.EntMan.GetEntity(netSeen));

        await server.WaitPost(() => server.EntMan.DeleteEntity(broken));

        for (var i = 0; i < 10; i++)
        {
            if (i == 3)
                await server.WaitPost(() => session.ViewSubscriptions.Remove(broken));

            await RunTicksSync(server, client, 1);
            Assert.That(meta.Flags & MetaDataFlags.Detached, Is.EqualTo(MetaDataFlags.None), $"left view in tick {i}");
            Assert.That(states.IsQueuedForDetach(netSeen), Is.False, $"about to leave view in tick {i}");
        }
    }
}
