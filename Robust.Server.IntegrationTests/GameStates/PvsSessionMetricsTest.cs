using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.GameStates;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Player;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: the per-session PVS metrics count every phase for a connected player, async jobs included. Metrics are
/// process-wide and other tests run alongside, so this only checks that each one moved.
/// </summary>
public sealed class PvsSessionMetricsTest : RobustIntegrationTest
{
    private static readonly string[] Phases = { "build", "serialize", "ack", "leave", "send" };
    private static readonly string[] Kinds = { "in_view", "states", "acked", "leave_walked" };

    [Test]
    public async Task PhasesAndCountsMoveForAConnectedPlayer()
    {
        await using var pair = await StartConnectedPair();
        var (client, server) = pair;

        var sEntMan = server.ResolveDependency<IEntityManager>();
        var confMan = server.ResolveDependency<IConfigurationManager>();
        var sPlayerMan = server.ResolveDependency<ISharedPlayerManager>();

        server.Post(() =>
        {
            confMan.SetCVar(CVars.NetPVS, true);
            confMan.SetCVar(CVars.NetPvsSessionMetrics, true);
        });

        await RunTicksSync(server, client, 5);

        EntityUid other = default;
        EntityCoordinates coords = default;
        await server.WaitPost(() =>
        {
            var map = server.System<SharedMapSystem>().CreateMap();
            coords = new EntityCoordinates(map, default);
            var player = sEntMan.SpawnEntity(null, coords);
            other = sEntMan.SpawnEntity(null, coords);

            var session = sPlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, player);
            sPlayerMan.JoinGame(session);
        });

        await RunTicksSync(server, client, 5);

        var seconds = Phases.Select(PvsSystem.SessionSecondsRecorded).ToArray();
        var counts = Kinds.Select(PvsSystem.SessionEntitiesCounted).ToArray();
        var lagSamples = PvsSystem.AckLagSamples;

        // Something in view changes, so a state carries an entity.
        await server.WaitPost(() =>
            sEntMan.System<SharedTransformSystem>().SetCoordinates(other, coords.Offset(new System.Numerics.Vector2(1, 0))));
        await RunTicksSync(server, client, 20);

        Assert.Multiple(() =>
        {
            for (var i = 0; i < Phases.Length; i++)
            {
                Assert.That(PvsSystem.SessionSecondsRecorded(Phases[i]), Is.GreaterThan(seconds[i]),
                    $"no time recorded for phase {Phases[i]}");
            }

            for (var i = 0; i < Kinds.Length; i++)
            {
                Assert.That(PvsSystem.SessionEntitiesCounted(Kinds[i]), Is.GreaterThan(counts[i]),
                    $"no entities counted for {Kinds[i]}");
            }

            Assert.That(PvsSystem.AckLagSamples, Is.GreaterThan(lagSamples), "no ack lag recorded");
        });
    }
}
