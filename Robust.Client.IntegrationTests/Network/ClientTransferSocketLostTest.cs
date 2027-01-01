using System.Net;
using System.Net.Sockets;
using Moq;
using NUnit.Framework;
using Robust.Client.Network.Transfer;
using Robust.Shared;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Network.Messages.Transfer;

namespace Robust.Client.IntegrationTests.Network;

/// <summary>
/// Lupine: a client that loses its transfer socket disconnects while it is joining, as the official one does, and asks for
/// the game connection once it is in.
/// </summary>
[TestFixture, NonParallelizable]
[TestOf(typeof(ClientTransferManager))]
internal sealed class ClientTransferSocketLostTest
{
    private readonly List<NetMessage> _sent = new();
    private readonly List<Action> _mainThread = new();
    private ProcessMessage<MsgTransferInit>? _initHandler;
    private Mock<IClientNetManager> _net = default!;
    private Mock<INetChannel> _channel = default!;
    private ClientTransferManager _manager = default!;
    private int _handshakes;
    private SynchronizationContext? _oldContext;

    [SetUp]
    public void SetUp()
    {
        // The socket below never connects, and the exception of an async void method goes to the context it started on.
        _oldContext = SynchronizationContext.Current;
        SynchronizationContext.SetSynchronizationContext(new DiscardingContext());

        _sent.Clear();
        _mainThread.Clear();
        _handshakes = 0;

        _channel = new Mock<INetChannel>();
        _channel.SetupGet(c => c.IsConnected).Returns(true);
        _channel.SetupGet(c => c.UserId).Returns(new NetUserId(Guid.NewGuid()));
        _channel.SetupGet(c => c.RemoteEndPoint).Returns(new IPEndPoint(IPAddress.Loopback, 1212));

        _net = new Mock<IClientNetManager>();
        _net.SetupGet(n => n.ServerChannel).Returns(_channel.Object);
        _net.Setup(n => n.ClientSendMessage(It.IsAny<NetMessage>())).Callback<NetMessage>(_sent.Add);
        _net.Setup(n => n.RegisterNetMessage(It.IsAny<ProcessMessage<MsgTransferInit>?>(), It.IsAny<NetMessageAccept>()))
            .Callback<ProcessMessage<MsgTransferInit>?, NetMessageAccept>((handler, _) => _initHandler = handler);

        var log = new Mock<ILogManager>();
        log.Setup(l => l.GetSawmill(It.IsAny<string>())).Returns(new Mock<ISawmill>().Object);
        var tasks = new Mock<ITaskManager>();
        tasks.Setup(t => t.RunOnMainThread(It.IsAny<Action>())).Callback<Action>(_mainThread.Add);
        var cfg = new Mock<IConfigurationManager>();
        cfg.Setup(c => c.GetCVar(CVars.TransferArtificialDelay)).Returns(false);

        _manager = new ClientTransferManager(_net.Object, log.Object, tasks.Object, cfg.Object);
        _manager.Initialize();
        _manager.ClientHandshakeComplete += () => _handshakes++;

        Init(($"ws://127.0.0.1:{ClosedPort()}/rt_transfer_init", new byte[32]));
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_oldContext);
    }

    [Test]
    public void LossWhileJoiningDisconnects()
    {
        _manager.TransferSocketLost(_channel.Object);
        RunMainThread();

        // The server knows this reason, and gives the next join the game connection.
        _channel.Verify(c => c.Disconnect("Error in transfer socket"), Times.Once);
        Assert.That(_sent, Is.Empty);
    }

    [Test]
    public void LossInTheGameAsksForTheGameConnection()
    {
        _manager.SetJoined();
        _manager.TransferSocketLost(_channel.Object);
        _manager.TransferSocketLost(_channel.Object);
        RunMainThread();

        _channel.Verify(c => c.Disconnect(It.IsAny<string>()), Times.Never);
        Assert.That(_sent, Has.Count.EqualTo(1), "it should ask once, however often the loss is reported");
        Assert.That(_sent[0], Is.TypeOf<MsgTransferAckInit>());

        Init(null);
        Assert.Multiple(() =>
        {
            Assert.That(_sent, Has.Count.EqualTo(2), "the client never acknowledged the answer");
            Assert.That(_handshakes, Is.Zero, "the join handshake completed again");
        });

        // On the game connection now, so a late report about the old socket changes nothing.
        _manager.TransferSocketLost(_channel.Object);
        RunMainThread();
        Assert.That(_sent, Has.Count.EqualTo(2));
    }

    [Test]
    public void NextJoinDisconnectsAgain()
    {
        _manager.SetJoined();
        _net.Raise(n => n.Disconnect += null, new NetDisconnectedArgs(_channel.Object, "quit"));
        _manager.TransferSocketLost(_channel.Object);

        _channel.Verify(c => c.Disconnect("Error in transfer socket"), Times.Once);
    }

    private void Init((string, byte[])? http)
    {
        Assert.That(_initHandler, Is.Not.Null, "the manager never registered its init handler");
        _initHandler!(new MsgTransferInit { MsgChannel = _channel.Object, HttpInfo = http });
    }

    private void RunMainThread()
    {
        foreach (var action in _mainThread.ToArray())
        {
            action();
        }

        _mainThread.Clear();
    }

    private static int ClosedPort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint) socket.LocalEndPoint!).Port;
    }

    private sealed class DiscardingContext : SynchronizationContext
    {
        public override void Post(SendOrPostCallback d, object? state)
        {
        }
    }
}
