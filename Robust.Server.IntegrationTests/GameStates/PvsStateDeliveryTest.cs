using System.Linq;
using System.Threading.Tasks;
using Lidgren.Network;
using NUnit.Framework;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Network.Messages;
using Robust.Shared.Player;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: which states go reliably (net.pvs_reliable_size), and that a client far behind on acks gets its state
/// without an error when an entity's only changes are ones it may not see.
/// </summary>
public sealed class PvsStateDeliveryTest : RobustIntegrationTest
{
    [Test]
    [TestCase(488, 488, false, NetDeliveryMethod.Unreliable)]
    [TestCase(488, 489, false, NetDeliveryMethod.ReliableUnordered)]
    [TestCase(488, 10, true, NetDeliveryMethod.ReliableUnordered)]
    [TestCase(0, 100_000, false, NetDeliveryMethod.Unreliable)]
    [TestCase(0, 100_000, true, NetDeliveryMethod.ReliableUnordered)]
    public void LargeStatesAreReliable(int limit, int size, bool forced, NetDeliveryMethod expected)
    {
        var msg = new MsgState
        {
            ReliableSize = limit,
            ForceSendReliably = forced,
            HasWritten = true,
            MsgSize = size,
        };

        Assert.That(msg.DeliveryMethod, Is.EqualTo(expected));
    }

    /// <summary>
    /// With PVS off, a client more than DirtyBufferSize ticks behind has its state built from every entity. One whose
    /// only change is an owner-only component of someone else's has nothing for it. Any logged error fails the test.
    /// </summary>
    [Test]
    public async Task OwnerOnlyChangeIsSkippedFarBehind()
    {
        var serverOptions = new ServerIntegrationOptions { Pool = false };
        serverOptions.CVarOverrides[CVars.NetPVS.Name] = "false";

        await using var pair = await StartConnectedPair(serverOptions, new ClientIntegrationOptions { Pool = false });
        var (client, server) = pair;
        await RunTicksSync(server, client, 10);

        EntityUid mob = default;
        await server.WaitPost(() =>
        {
            var entMan = server.EntMan;
            var map = server.System<SharedMapSystem>().CreateMap();
            var player = entMan.SpawnEntity(null, new EntityCoordinates(map, default));
            var session = server.PlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, player);
            server.PlayerMan.JoinGame(session);

            mob = entMan.SpawnEntity(null, new EntityCoordinates(map, default));
            entMan.AddComponent<PvsOwnerOnlyTestComponent>(mob);
        });

        await RunTicksSync(server, client, 20);
        var netMob = server.EntMan.GetNetEntity(mob);
        Assert.That(client.EntMan.EntityExists(client.EntMan.GetEntity(netMob)), Is.True);

        // No client ticks, so no acks: the server falls back to building the state from every entity.
        for (var i = 0; i < 5; i++)
        {
            await server.WaitRunTicks(10);
            await server.WaitPost(() =>
                server.EntMan.Dirty(mob, server.EntMan.GetComponent<PvsOwnerOnlyTestComponent>(mob)));
        }

        await server.WaitRunTicks(2);
        await RunTicksSync(server, client, 20);
        Assert.That(client.EntMan.EntityExists(client.EntMan.GetEntity(netMob)), Is.True);
    }
}

[RegisterComponent, NetworkedComponent]
public sealed partial class PvsOwnerOnlyTestComponent : Component
{
    public override bool SendOnlyToOwner => true;
}
