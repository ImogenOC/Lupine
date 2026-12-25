using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Net;
using System.Net.WebSockets;
using System.Threading;
using System.Threading.Tasks;
using Lidgren.Network;
using Microsoft.Extensions.Primitives;
using Moq;
using NUnit.Framework;
using Robust.Server.Network.Transfer;
using Robust.Server.ServerStatus;
using Robust.Shared;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Network.Messages.Transfer;
using Robust.Shared.Network.Transfer;

namespace Robust.UnitTesting.Server.Network;

/// <summary>
/// Wolfgate: a client that never reaches the websocket transfer channel is switched to the game connection with a
/// second transfer init, which a stock client follows; it is remembered and gets the game connection at once next time.
/// </summary>
[TestFixture, NonParallelizable]
[TestOf(typeof(ServerTransferManager))]
public sealed class TransferFallbackTest
{
    private const float FallbackSeconds = 0.2f;

    private List<MsgTransferInit> _inits = new();
    private ProcessMessage<MsgTransferAckInit>? _ackHandler;
    private Mock<IServerNetManager> _net = default!;
    private Mock<IConfigurationManager> _cfg = default!;
    private ServerTransferManager _manager = default!;
    private StatusHostHandlerAsync? _requestHandler;

    private void Setup(bool http, bool remember)
    {
        // A fresh list each test: a handshake left pending by an earlier test still falls back later.
        var inits = new List<MsgTransferInit>();
        _inits = inits;
        _ackHandler = null;

        _cfg = new Mock<IConfigurationManager>();
        _cfg.Setup(c => c.GetCVar(CVars.TransferHttp)).Returns(http);
        _cfg.Setup(c => c.GetCVar(CVars.TransferHttpEndpoint)).Returns("http://localhost:1212/");
        _cfg.Setup(c => c.GetCVar(CVars.TransferStreamLimit)).Returns(10);
        _cfg.Setup(c => c.GetCVar(CVars.TransferHttpFallbackSeconds)).Returns(FallbackSeconds);
        _cfg.Setup(c => c.GetCVar(CVars.TransferHttpFallbackRemember)).Returns(remember);

        _net = new Mock<IServerNetManager>();
        _net.Setup(n => n.ServerSendMessage(It.IsAny<NetMessage>(), It.IsAny<INetChannel>()))
            .Callback<NetMessage, INetChannel>((msg, _) =>
            {
                if (msg is MsgTransferInit init)
                {
                    lock (inits)
                    {
                        inits.Add(init);
                    }
                }
            });
        _net.Setup(n => n.RegisterNetMessage(It.IsAny<ProcessMessage<MsgTransferAckInit>?>(), It.IsAny<NetMessageAccept>()))
            .Callback<ProcessMessage<MsgTransferAckInit>?, NetMessageAccept>((handler, _) => _ackHandler = handler);

        var log = new Mock<ILogManager>();
        log.Setup(l => l.GetSawmill(It.IsAny<string>())).Returns(new Mock<ISawmill>().Object);

        var host = new Mock<IStatusHost>();
        host.Setup(h => h.AddHandler(It.IsAny<StatusHostHandlerAsync>()))
            .Callback<StatusHostHandlerAsync>(handler => _requestHandler = handler);

        _manager = new ServerTransferManager(
            _cfg.Object,
            host.Object,
            _net.Object,
            log.Object,
            new Mock<ITaskManager>().Object);
        _manager.Initialize();
    }

    private static Mock<INetChannel> NewChannel(NetUserId user, string? address = null)
    {
        var channel = new Mock<INetChannel>();
        channel.SetupGet(c => c.UserId).Returns(user);
        channel.SetupGet(c => c.IsConnected).Returns(true);
        if (address != null)
            channel.SetupGet(c => c.RemoteEndPoint).Returns(new IPEndPoint(IPAddress.Parse(address), 50000));
        return channel;
    }

    private void Ack(INetChannel channel)
    {
        Assert.That(_ackHandler, Is.Not.Null, "the manager never registered its ack handler");
        _ackHandler!(new MsgTransferAckInit { MsgChannel = channel });
    }

    private List<MsgTransferInit> Inits()
    {
        lock (_inits)
        {
            return _inits.ToList();
        }
    }

    [Test]
    public async Task UnreachedSocketFallsBackAndIsRemembered()
    {
        Setup(http: true, remember: true);
        var user = new NetUserId(Guid.NewGuid());
        var channel = NewChannel(user);

        var handshake = _manager.ServerHandshake(channel.Object);
        Assert.That(Inits(), Has.Count.EqualTo(1));
        Assert.That(Inits()[0].HttpInfo, Is.Not.Null, "the first init should offer the websocket");
        Assert.That(_manager.GetMode(user), Is.EqualTo(TransferChannelMode.WebSocket));

        // Nothing connects the socket; past the timeout a second init without it goes out.
        await Task.Delay(TimeSpan.FromSeconds(FallbackSeconds * 4));
        Assert.That(Inits(), Has.Count.EqualTo(2), "no fallback init after the timeout");
        Assert.That(Inits()[1].HttpInfo, Is.Null, "the fallback init must not offer the websocket");
        Assert.That(_manager.GetMode(user), Is.EqualTo(TransferChannelMode.WebSocketFailed));
        Assert.That(handshake.IsCompleted, Is.False, "the handshake waits for the client's ack of the fallback");

        Ack(channel.Object);
        await handshake.WaitAsync(TimeSpan.FromSeconds(5));

        // The player leaves and joins again: straight to the game connection, no websocket offered.
        _net.Raise(n => n.Disconnect += null, new NetDisconnectedArgs(channel.Object, "Disconnected: quit"));
        var second = _manager.ServerHandshake(channel.Object);
        Assert.That(Inits(), Has.Count.EqualTo(3));
        Assert.That(Inits()[2].HttpInfo, Is.Null, "a remembered player was offered the websocket again");
        Assert.That(_manager.GetMode(user), Is.EqualTo(TransferChannelMode.WebSocketFailed));

        Ack(channel.Object);
        await second.WaitAsync(TimeSpan.FromSeconds(5));
    }

    [Test]
    public async Task TransferSocketKickIsRemembered()
    {
        Setup(http: true, remember: true);
        var user = new NetUserId(Guid.NewGuid());
        var channel = NewChannel(user);

        _ = _manager.ServerHandshake(channel.Object);
        Assert.That(_manager.GetMode(user), Is.EqualTo(TransferChannelMode.WebSocket));

        // A stock client whose socket errors disconnects itself with this reason.
        _net.Raise(n => n.Disconnect += null, new NetDisconnectedArgs(channel.Object, "Error in transfer socket"));

        var next = _manager.ServerHandshake(channel.Object);
        Assert.That(Inits().Last().HttpInfo, Is.Null, "a player kicked by its socket was offered it again");
        Ack(channel.Object);
        await next.WaitAsync(TimeSpan.FromSeconds(5));
        await Task.CompletedTask;
    }

    /// <summary>Lupine: a failure is remembered for the address it happened on; another network gets the socket.</summary>
    [Test]
    public void AnotherAddressIsOfferedTheSocketAgain()
    {
        Setup(http: true, remember: true);
        var user = new NetUserId(Guid.NewGuid());
        var home = NewChannel(user, "203.0.113.10");

        _ = _manager.ServerHandshake(home.Object);
        _net.Raise(n => n.Disconnect += null, new NetDisconnectedArgs(home.Object, "Error in transfer socket"));

        var vpn = NewChannel(user, "198.51.100.20");
        _ = _manager.ServerHandshake(vpn.Object);
        Assert.That(Inits().Last().HttpInfo, Is.Not.Null, "a join from another address should be offered the socket");
        Assert.That(_manager.GetMode(user), Is.EqualTo(TransferChannelMode.WebSocket));
    }

    /// <summary>Lupine: a join from another address leaves the first address's failure remembered.</summary>
    [Test]
    public void ReturningToTheFailedAddressIsStillRemembered()
    {
        Setup(http: true, remember: true);
        var user = new NetUserId(Guid.NewGuid());
        var home = NewChannel(user, "203.0.113.10");

        _ = _manager.ServerHandshake(home.Object);
        _net.Raise(n => n.Disconnect += null, new NetDisconnectedArgs(home.Object, "Error in transfer socket"));

        var vpn = NewChannel(user, "198.51.100.20");
        _ = _manager.ServerHandshake(vpn.Object);
        Assert.That(Inits().Last().HttpInfo, Is.Not.Null);
        _net.Raise(n => n.Disconnect += null, new NetDisconnectedArgs(vpn.Object, "Disconnected: quit"));

        var homeAgain = NewChannel(user, "203.0.113.10");
        _ = _manager.ServerHandshake(homeAgain.Object);
        Assert.That(Inits().Last().HttpInfo, Is.Null, "the failed address should still get the game connection");
        Assert.That(_manager.GetMode(user), Is.EqualTo(TransferChannelMode.WebSocketFailed));
    }

    /// <summary>Lupine: the memory expires after transfer.http_fallback_remember_minutes.</summary>
    [Test]
    public async Task RememberingExpires()
    {
        Setup(http: true, remember: true);
        _cfg.Setup(c => c.GetCVar(CVars.TransferHttpFallbackRememberMinutes)).Returns(0.001f); // 60 ms
        var user = new NetUserId(Guid.NewGuid());
        var channel = NewChannel(user, "203.0.113.10");

        _ = _manager.ServerHandshake(channel.Object);
        _net.Raise(n => n.Disconnect += null, new NetDisconnectedArgs(channel.Object, "Error in transfer socket"));

        await Task.Delay(TimeSpan.FromMilliseconds(300));
        _ = _manager.ServerHandshake(channel.Object);
        Assert.That(Inits().Last().HttpInfo, Is.Not.Null, "an expired failure should be offered the socket again");
    }

    [Test]
    public async Task ForgettingOffersTheSocketAgain()
    {
        Setup(http: true, remember: false);
        var user = new NetUserId(Guid.NewGuid());
        var channel = NewChannel(user);

        var handshake = _manager.ServerHandshake(channel.Object);
        await Task.Delay(TimeSpan.FromSeconds(FallbackSeconds * 4));
        Ack(channel.Object);
        await handshake.WaitAsync(TimeSpan.FromSeconds(5));

        _net.Raise(n => n.Disconnect += null, new NetDisconnectedArgs(channel.Object, "Disconnected: quit"));
        _ = _manager.ServerHandshake(channel.Object);
        Assert.That(Inits().Last().HttpInfo, Is.Not.Null, "with remembering off the websocket should be offered again");
    }

    /// <summary>Lupine: a client in the game that lost its socket asks for the game connection and gets it.</summary>
    [Test]
    public async Task LostSocketIsReplacedOnRequest()
    {
        Setup(http: true, remember: true);
        var user = new NetUserId(Guid.NewGuid());
        var moved = new List<INetChannel>();
        _manager.MovedToGameConnection += moved.Add;
        var channel = await StartMove(user);
        Assert.Multiple(() =>
        {
            Assert.That(Inits(), Has.Count.EqualTo(2));
            Assert.That(Inits().Last().HttpInfo, Is.Null, "the answer must not offer a socket");
            Assert.That(_manager.GetMode(user), Is.EqualTo(TransferChannelMode.WebSocketFailed));
            Assert.That(moved, Is.Empty, "the client hasn't acknowledged the move yet");
        });

        Ack(channel.Object);
        Assert.That(moved, Is.EqualTo(new[] { channel.Object }));

        // Asking again and again does nothing.
        for (var i = 0; i < 10; i++)
        {
            Ack(channel.Object);
        }

        Assert.Multiple(() =>
        {
            Assert.That(moved, Has.Count.EqualTo(1));
            Assert.That(Inits(), Has.Count.EqualTo(2));
        });
        channel.Verify(c => c.Disconnect(It.IsAny<string>()), Times.Never);

        // Remembered, as after a disconnect.
        _net.Raise(n => n.Disconnect += null, new NetDisconnectedArgs(channel.Object, "Disconnected: quit"));
        _ = _manager.ServerHandshake(channel.Object);
        Assert.That(Inits().Last().HttpInfo, Is.Null);
    }

    /// <summary>Lupine: a transfer started during the move is sent once the client is ready, and not before.</summary>
    [Test]
    public async Task TransferDuringTheMoveIsHeldBack()
    {
        Setup(http: true, remember: true);
        var channel = await StartMove(new NetUserId(Guid.NewGuid()));

        var sent = Send(_manager.StartTransfer(channel.Object, Start));
        await Task.Delay(100);
        Assert.That(sent.IsCompleted, Is.False);
        channel.Verify(c => c.SendMessage(It.IsAny<NetMessage>()), Times.Never);

        Ack(channel.Object);
        await sent.WaitAsync(TimeSpan.FromSeconds(5));
        channel.Verify(c => c.SendMessage(It.IsAny<MsgTransferData>()), Times.AtLeastOnce);
    }

    /// <summary>Lupine: a synchronous write must not wait for a move that only its own thread can finish.</summary>
    [Test]
    public async Task SynchronousTransferDuringTheMoveIsDropped()
    {
        Setup(http: true, remember: true);
        var channel = await StartMove(new NetUserId(Guid.NewGuid()));

        await Task.Run(() =>
        {
            using var stream = _manager.StartTransfer(channel.Object, Start);
            stream.Write(new byte[100_000]);
        }).WaitAsync(TimeSpan.FromSeconds(5));

        Ack(channel.Object);
        channel.Verify(c => c.SendMessage(It.IsAny<NetMessage>()), Times.Never);
    }

    /// <summary>Lupine: only so many transfers wait for one player, and starting more doesn't throw.</summary>
    [Test]
    public async Task TransfersDuringTheMoveAreLimited()
    {
        Setup(http: true, remember: true);
        var channel = await StartMove(new NetUserId(Guid.NewGuid()));

        for (var i = 0; i < ServerTransferManager.MaxHeldTransfers; i++)
        {
            Assert.That(_manager.StartTransfer(channel.Object, Start), Is.TypeOf<HeldTransferStream>());
        }

        Assert.That(_manager.StartTransfer(channel.Object, Start), Is.SameAs(Stream.Null));
    }

    /// <summary>Lupine: a client that never acknowledges its move is disconnected, once, and what waited for it fails.</summary>
    [Test]
    public async Task ClientThatNeverAcknowledgesTheMoveIsDisconnected()
    {
        Setup(http: true, remember: true);
        _manager.MoveTimeout = TimeSpan.FromMilliseconds(200);
        var channel = await StartMove(new NetUserId(Guid.NewGuid()));
        var disconnects = 0;
        channel.Setup(c => c.Disconnect(It.IsAny<string>())).Callback(() => disconnects++);
        var sent = Send(_manager.StartTransfer(channel.Object, Start));

        _manager.FrameUpdate();
        Assert.That(disconnects, Is.Zero, "it had no time to answer");

        for (var i = 0; i < 250 && disconnects == 0; i++)
        {
            await Task.Delay(20);
            _manager.FrameUpdate();
        }

        _manager.FrameUpdate();
        Assert.That(disconnects, Is.EqualTo(1));
        Assert.DoesNotThrow(() => _manager.StartTransfer(channel.Object, Start));

        _net.Raise(n => n.Disconnect += null, new NetDisconnectedArgs(channel.Object, "Disconnected: too slow"));
        Assert.ThrowsAsync<IOException>(async () => await sent.WaitAsync(TimeSpan.FromSeconds(5)));
    }

    /// <summary>Lupine: a client that leaves during its move leaves nothing behind.</summary>
    [Test]
    public async Task LeavingDuringTheMove()
    {
        Setup(http: true, remember: true);
        _manager.MoveTimeout = TimeSpan.FromMilliseconds(50);
        var user = new NetUserId(Guid.NewGuid());
        var moved = 0;
        _manager.MovedToGameConnection += _ => moved++;
        var channel = await StartMove(user);
        var sent = Send(_manager.StartTransfer(channel.Object, Start));

        _net.Raise(n => n.Disconnect += null, new NetDisconnectedArgs(channel.Object, "Disconnected: quit"));
        Assert.ThrowsAsync<IOException>(async () => await sent.WaitAsync(TimeSpan.FromSeconds(5)));

        await Task.Delay(100);
        _manager.FrameUpdate();
        channel.Verify(c => c.Disconnect(It.IsAny<string>()), Times.Never);
        channel.Verify(c => c.SendMessage(It.IsAny<NetMessage>()), Times.Never);

        // The next join is an ordinary one on the game connection.
        var next = _manager.ServerHandshake(channel.Object);
        Ack(channel.Object);
        await next.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.That(moved, Is.Zero);
    }

    private static readonly TransferStartInfo Start = new() { MessageKey = "test" };

    private static async Task Send(Stream stream)
    {
        await using (stream)
        {
            await stream.WriteAsync(new byte[1000]);
        }
    }

    /// <summary>Joins a client over the socket and has it ask for the game connection.</summary>
    private async Task<Mock<INetChannel>> StartMove(NetUserId user)
    {
        var channel = NewChannel(user);
        channel.Setup(c => c.CanSendImmediately(It.IsAny<NetDeliveryMethod>(), It.IsAny<int>())).Returns(true);
        var handshake = _manager.ServerHandshake(channel.Object);
        await ConnectSocket(user);
        await handshake.WaitAsync(TimeSpan.FromSeconds(5));
        channel.SetupGet(c => c.IsHandshakeComplete).Returns(true);

        Ack(channel.Object);
        return channel;
    }

    /// <summary>Lupine: an ack nobody asked for still disconnects a client that isn't in yet.</summary>
    [Test]
    public void UnexpectedAckDuringTheHandshakeDisconnects()
    {
        Setup(http: true, remember: true);
        var channel = NewChannel(new NetUserId(Guid.NewGuid()));

        _ = _manager.ServerHandshake(channel.Object);
        Ack(channel.Object);

        channel.Verify(c => c.Disconnect("Not lidgren"), Times.Once);
        Assert.That(Inits(), Has.Count.EqualTo(1));
    }

    /// <summary>Connects the socket the last init offered, as a client would.</summary>
    private async Task ConnectSocket(NetUserId user)
    {
        Assert.That(_requestHandler, Is.Not.Null, "the manager never registered its request handler");
        var (url, key) = Inits().Last().HttpInfo!.Value;
        var context = new Mock<IStatusHandlerContext>();
        context.SetupGet(c => c.Url).Returns(new Uri(url));
        context.SetupGet(c => c.IsWebSocketRequest).Returns(true);
        context.SetupGet(c => c.RequestHeaders).Returns(new Dictionary<string, StringValues>
        {
            [TransferImplWebSocket.KeyHeaderName] = Convert.ToBase64String(key),
            [TransferImplWebSocket.UserIdHeaderName] = user.ToString(),
        });
        context.Setup(c => c.AcceptWebSocketAsync()).ReturnsAsync(new SilentWebSocket());
        Assert.That(await _requestHandler!(context.Object), Is.True);
    }

    [Test]
    public async Task HttpOffUsesTheGameConnection()
    {
        Setup(http: false, remember: true);
        var user = new NetUserId(Guid.NewGuid());
        var channel = NewChannel(user);

        var handshake = _manager.ServerHandshake(channel.Object);
        Assert.That(Inits(), Has.Count.EqualTo(1));
        Assert.That(Inits()[0].HttpInfo, Is.Null);
        Assert.That(_manager.GetMode(user), Is.EqualTo(TransferChannelMode.GameConnection));

        Ack(channel.Object);
        await handshake.WaitAsync(TimeSpan.FromSeconds(5));
    }

    /// <summary>A socket that stays open and never receives anything.</summary>
    private sealed class SilentWebSocket : WebSocket
    {
        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => WebSocketState.Open;
        public override string? SubProtocol => null;

        public override void Abort()
        {
        }

        public override Task CloseAsync(WebSocketCloseStatus status, string? description, CancellationToken cancel)
        {
            return Task.CompletedTask;
        }

        public override Task CloseOutputAsync(WebSocketCloseStatus status, string? description, CancellationToken cancel)
        {
            return Task.CompletedTask;
        }

        public override void Dispose()
        {
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancel)
        {
            await Task.Delay(Timeout.Infinite, cancel);
            throw new OperationCanceledException(cancel);
        }

        public override Task SendAsync(
            ArraySegment<byte> buffer,
            WebSocketMessageType type,
            bool endOfMessage,
            CancellationToken cancel)
        {
            return Task.CompletedTask;
        }
    }
}
