using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.GameStates;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;
using Robust.Shared.Map;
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
}
