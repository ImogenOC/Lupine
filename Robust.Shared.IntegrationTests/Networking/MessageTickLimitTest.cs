using System.Linq;
using System.Threading.Tasks;
using Moq;
using NUnit.Framework;
using Robust.Server.Configuration;
using Robust.Server.GameObjects;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Input;
using Robust.Shared.Map;
using Robust.Shared.Network;
using Robust.Shared.Network.Messages;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;

namespace Robust.UnitTesting.Shared.Networking;

/// <summary>
/// Lupine: a client's message is held for at most <see cref="NetTickLimit.MaxSecondsAhead"/> seconds whatever tick it
/// carries, and not at all once the client has left.
/// </summary>
[TestOf(typeof(NetTickLimit))]
internal sealed partial class MessageTickLimitTest : RobustIntegrationTest
{
    private const int TickRate = 30;
    private const int LimitTicks = NetTickLimit.MaxSecondsAhead * TickRate;

    [Test]
    [TestCase(90u, 90u)]
    [TestCase(100u, 100u)]
    [TestCase(110u, 110u)]
    [TestCase(100u + LimitTicks, 100u + LimitTicks)]
    [TestCase(101u + LimitTicks, 100u + LimitTicks)]
    [TestCase(uint.MaxValue, 100u + LimitTicks)]
    public void Clamp(uint tick, uint expected)
    {
        Assert.That(NetTickLimit.Clamp(new GameTick(tick), Timing(100)), Is.EqualTo(new GameTick(expected)));
    }

    [Test]
    public void ClampNearTheEndOfTheRange()
    {
        var now = uint.MaxValue - 5;
        Assert.That(NetTickLimit.Clamp(new GameTick(uint.MaxValue), Timing(now)), Is.EqualTo(GameTick.MaxValue));
    }

    [Test]
    public async Task MessagesAreHandledWithinTheLimit()
    {
        await using var pair = await Start();
        var (client, server) = pair;
        var system = server.System<TickLimitTestSystem>();
        var (entities, config) = Managers(server);

        await Send(client, new GameTick(uint.MaxValue));
        await server.WaitRunTicks(5);
        Assert.Multiple(() =>
        {
            Assert.That(entities.QueuedMessages, Is.EqualTo(1));
            Assert.That(config.QueuedMessages, Is.EqualTo(1));
            Assert.That(system.Received, Is.Zero);
        });

        await RunTicksSync(server, client, LimitTicks + 5);
        Assert.Multiple(() =>
        {
            Assert.That(entities.QueuedMessages, Is.Zero);
            Assert.That(config.QueuedMessages, Is.Zero);
            Assert.That(system.Received, Is.EqualTo(1));
        });
    }

    [Test]
    public async Task InputIsHandledWithinTheLimit()
    {
        await using var pair = await Start();
        var (client, server) = pair;
        var (entities, _) = Managers(server);
        var session = server.PlayerMan.Sessions.Single();
        var last = entities.GetLastMessageSequence(session);

        await client.WaitPost(() => client.ResolveDependency<IClientNetManager>().ClientSendMessage(new MsgInputCmds
        {
            PreviousSequence = last,
            Commands = [Command(last + 1, uint.MaxValue), Command(last + 2, 5)],
        }));
        await server.WaitRunTicks(5);
        Assert.That(entities.QueuedMessages, Is.EqualTo(2));

        // The second carries a tick long past, but never goes before the first.
        await server.WaitRunTicks(LimitTicks + 5);
        Assert.Multiple(() =>
        {
            Assert.That(entities.QueuedMessages, Is.Zero);
            Assert.That(entities.GetLastMessageSequence(session), Is.EqualTo(last + 2));
        });

        static FullInputCmdMessage Command(uint sequence, uint tick)
        {
            return new FullInputCmdMessage(new GameTick(tick), 0, new KeyFunctionId(1), BoundKeyState.Up,
                NetCoordinates.Invalid, ScreenCoordinates.Invalid, NetEntity.Invalid)
            {
                InputSequence = sequence,
            };
        }
    }

    [Test]
    public async Task LeavingDropsWaitingMessages()
    {
        await using var pair = await Start();
        var (client, server) = pair;
        var (entities, config) = Managers(server);

        await Send(client, new GameTick(uint.MaxValue));
        await server.WaitRunTicks(5);
        Assert.That(entities.QueuedMessages + config.QueuedMessages, Is.EqualTo(2));

        await DisconnectClient(server, client);
        Assert.That(entities.QueuedMessages + config.QueuedMessages, Is.Zero);
    }

    private static async Task Send(ClientIntegrationInstance client, GameTick tick)
    {
        await client.WaitPost(() =>
        {
            var net = client.ResolveDependency<IClientNetManager>();
            net.ClientSendMessage(new MsgEntity
            {
                Type = EntityMessageType.SystemMessage,
                SystemMessage = new TickLimitTestEvent(),
                SourceTick = tick,
            });
            net.ClientSendMessage(new MsgConVars
            {
                Tick = tick,
                NetworkedVars = [(CVars.NetPVSEntityBudget.Name, 60)],
            });
        });
    }

    private async Task<ConnectedIntegrationPair> Start()
    {
        var serverOptions = new ServerIntegrationOptions { Pool = false };
        serverOptions.CVarOverrides[CVars.NetTickrate.Name] = TickRate.ToString();
        var pair = await StartConnectedPair(serverOptions, new ClientIntegrationOptions { Pool = false });
        await RunTicksSync(pair.Server, pair.Client, 10);
        return pair;
    }

    private static (ServerEntityManager, NetConfigurationManager) Managers(ServerIntegrationInstance server)
    {
        return ((ServerEntityManager) server.EntMan,
            (NetConfigurationManager) server.ResolveDependency<IServerNetConfigurationManager>());
    }

    private static IGameTiming Timing(uint tick)
    {
        var timing = new Mock<IGameTiming>();
        timing.SetupGet(t => t.CurTick).Returns(new GameTick(tick));
        timing.SetupGet(t => t.TickRate).Returns(TickRate);
        return timing.Object;
    }

    public sealed partial class TickLimitTestSystem : EntitySystem
    {
        public int Received;

        public override void Initialize()
        {
            base.Initialize();
            SubscribeNetworkEvent<TickLimitTestEvent>((_, _) => Received++);
        }
    }

    [Serializable, NetSerializable]
    public sealed class TickLimitTestEvent : EntityEventArgs;
}
