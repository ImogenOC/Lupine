using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Net;
using System.Threading.Tasks;
using Robust.Server.ServerStatus;
using Robust.Shared;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Network.Messages.Transfer;
using Robust.Shared.Network.Transfer;

namespace Robust.Server.Network.Transfer;

internal sealed class ServerTransferManager : BaseTransferManager, ITransferManager, IServerTransferStatus
{
    internal const string TransferApiUrl = TransferImplWebSocket.ApiPath;

    private readonly IConfigurationManager _cfg;
    private readonly IStatusHost _statusHost;
    private readonly IServerNetManager _netManager;

    private readonly Dictionary<NetUserId, Player> _onlinePlayers = new();

    /// <summary>
    /// Wolfgate: when to forget each player and address whose transfer socket failed to connect or dropped. Joins from
    /// that address get the game connection straight away until then; each address of a player is kept on its own, so
    /// joining from another one doesn't drop it. Lupine: this was kept per player until restart, so one dropped socket
    /// left a player on the game connection for days, through a VPN or another network too. Written from the socket
    /// threads, so locked.
    /// </summary>
    private readonly Dictionary<(NetUserId User, IPAddress? Address), DateTime> _httpFailed = new();

    internal ServerTransferManager(IConfigurationManager cfg, IStatusHost statusHost, IServerNetManager netManager, ILogManager logManager, ITaskManager taskManager)
        : base(logManager, NetMessageAccept.Server, taskManager)
    {
        _cfg = cfg;
        _statusHost = statusHost;
        _netManager = netManager;
    }

    public void Initialize()
    {
        _netManager.RegisterNetMessage<MsgTransferInit>();
        _netManager.RegisterNetMessage<MsgTransferData>(RxTransferData, NetMessageAccept.Server | NetMessageAccept.Handshake);
        _netManager.RegisterNetMessage<MsgTransferAckInit>(RxTransferAckInit, NetMessageAccept.Server | NetMessageAccept.Handshake);

        _statusHost.AddHandler(HandleRequest);

        _netManager.Disconnect += NetManagerOnDisconnect;
    }

    private void RxTransferData(MsgTransferData message)
    {
        if (!_onlinePlayers.TryGetValue(message.MsgChannel.UserId, out var player)
            || player.Impl is not TransferImplLidgren lidgren)
        {
            message.MsgChannel.Disconnect("Not lidgren");
            return;
        }

        lidgren.ReceiveData(message);
    }

    private void RxTransferAckInit(MsgTransferAckInit message)
    {
        _onlinePlayers.TryGetValue(message.MsgChannel.UserId, out var player);

        // Lupine: a Lupine client that lost its socket asks for the game connection. An official one only ever answers.
        if (player?.Impl is ServerTransferImplWebSocket { WebSocket: not null } socket
            && message.MsgChannel.IsHandshakeComplete)
        {
            MoveToGameConnection(message.MsgChannel, player, socket);
            return;
        }

        if (player?.Impl is not TransferImplLidgren lidgren)
        {
            message.MsgChannel.Disconnect("Not lidgren");
            return;
        }

        lidgren.ReceiveInitAck();

        if (EndMove(player, true)) // Lupine
            MovedToGameConnection?.Invoke(message.MsgChannel);
    }

    /// <inheritdoc />
    public event Action<INetChannel>? MovedToGameConnection;

    /// <summary>Lupine: transfers that wait for one player's move. Any more are dropped.</summary>
    internal const int MaxHeldTransfers = 32;

    /// <summary>Lupine: how long a client may take to acknowledge its move before it is disconnected.</summary>
    internal TimeSpan MoveTimeout = TimeSpan.FromSeconds(30);

    /// <summary>Lupine: the players being moved to the game connection.</summary>
    private readonly List<(INetChannel Channel, Player Player)> _moving = new();

    /// <summary>
    /// Lupine: replaces the lost socket of a player in the game. Nothing is sent to them until their client has
    /// acknowledged the change, as it would refuse data before that. Happens at most once in a connection, as there is no
    /// way back to a socket.
    /// </summary>
    private void MoveToGameConnection(INetChannel channel, Player player, ServerTransferImplWebSocket socket)
    {
        Sawmill.Info($"{channel}: lost the transfer socket, moving to the game connection");
        MarkHttpFailed(channel);

        var lidgren = NewLidgren(channel);
        player.Move = new Move();
        player.Impl = lidgren;
        player.Mode = TransferChannelMode.WebSocketFailed;
        _moving.Add((channel, player));

        // The task is for the join handshake. Here the ack is handled when it comes, so nothing waits if it doesn't.
        _ = lidgren.ServerInit();
        socket.Dispose();
    }

    /// <summary>Lupine: ends a move and lets the transfers that waited for it go on or fail.</summary>
    /// <returns>Whether there was one.</returns>
    private bool EndMove(Player player, bool worked)
    {
        if (player.Move is not { } move)
            return false;

        player.Move = null;
        _moving.RemoveAll(entry => entry.Player == player);
        move.Done.TrySetResult(worked);
        return true;
    }

    /// <inheritdoc />
    public override void FrameUpdate()
    {
        base.FrameUpdate();

        // Lupine: disconnect clients that don't acknowledge their move.
        for (var i = _moving.Count - 1; i >= 0; i--)
        {
            var (channel, player) = _moving[i];
            var move = player.Move!;
            var elapsed = move.SinceCheck.Elapsed;
            move.SinceCheck.Restart();

            // The ack can't be read while the server stands still, so a long stop counts as a second.
            move.Waited += elapsed < TimeSpan.FromSeconds(1) ? elapsed : TimeSpan.FromSeconds(1);
            if (move.Waited < MoveTimeout)
                continue;

            // The move itself ends when the disconnect comes through.
            _moving.RemoveAt(i);
            Sawmill.Warning($"{channel}: didn't acknowledge the move to the game connection, disconnecting");
            channel.Disconnect("Your game did not answer the server in time. Please reconnect.");
        }
    }

    public Stream StartTransfer(INetChannel channel, TransferStartInfo startInfo)
    {
        if (!_onlinePlayers.TryGetValue(channel.UserId, out var player))
            throw new InvalidOperationException("Player is not connected yet!");

        // Lupine: hold it back until the move is over. Never throws, so a caller sending to everyone goes on.
        if (player.Move is { } move)
        {
            if (move.Held >= MaxHeldTransfers)
                return Stream.Null;

            move.Held++;
            var impl = player.Impl;
            return new HeldTransferStream(move.Done.Task, () => impl.StartTransfer(startInfo));
        }

        return player.Impl.StartTransfer(startInfo);
    }

    private async Task<bool> HandleRequest(IStatusHandlerContext context)
    {
        if (context.Url.AbsolutePath != TransferApiUrl)
            return false;

        if (!context.IsWebSocketRequest)
        {
            Sawmill.Verbose("HTTP request failed: not a websocket request");
            await context.RespondErrorAsync(HttpStatusCode.BadRequest);
            return true;
        }

        if (!context.RequestHeaders.TryGetValue(TransferImplWebSocket.UserIdHeaderName, out var userIdValue)
            || userIdValue.Count != 1)
        {
            Sawmill.Verbose("HTTP request failed: missing RT-UserId");
            await context.RespondErrorAsync(HttpStatusCode.BadRequest);
            return true;
        }

        if (!Guid.TryParse(userIdValue[0], out var userId))
        {
            Sawmill.Verbose($"HTTP request failed: UserID '{userId}' invalid");
            await context.RespondErrorAsync(HttpStatusCode.BadRequest);
            return true;
        }

        if (!_onlinePlayers.TryGetValue(new NetUserId(userId), out var player))
        {
            Sawmill.Warning($"HTTP request failed: UserID '{userId}' not online");
            await context.RespondErrorAsync(HttpStatusCode.BadRequest);
            return true;
        }

        if (player.Impl is not ServerTransferImplWebSocket serverWs)
        {
            Sawmill.Warning($"HTTP request failed: UserID '{userId}' is not using websocket transfer");
            await context.RespondErrorAsync(HttpStatusCode.Unauthorized);
            return true;
        }

        await serverWs.HandleApiRequest(new NetUserId(userId), context);
        return true;
    }

    public async Task ServerHandshake(INetChannel channel)
    {
        if (_onlinePlayers.ContainsKey(channel.UserId))
            throw new InvalidOperationException("We already have data for this user??");

        var transferHttpEnabled = _cfg.GetCVar(CVars.TransferHttp);

        // Wolfgate: a player whose socket failed before gets the game connection straight away.
        var knownBad = transferHttpEnabled && IsHttpFailed(channel);

        if (!transferHttpEnabled || knownBad)
        {
            var lidgren = NewLidgren(channel);
            _onlinePlayers.Add(channel.UserId, new Player
            {
                Impl = lidgren,
                Mode = knownBad ? TransferChannelMode.WebSocketFailed : TransferChannelMode.GameConnection,
            });

            if (knownBad)
                Sawmill.Info($"{channel}: using the game connection for transfers, as its socket failed earlier");

            await lidgren.ServerInit();
            return;
        }

        var socket = new ServerTransferImplWebSocket(Sawmill, this, _cfg, _netManager, channel);
        socket.MaxChannelCount = _cfg.GetCVar(CVars.TransferStreamLimit);

        var datum = new Player
        {
            Impl = socket,
            Mode = TransferChannelMode.WebSocket,
        };

        _onlinePlayers.Add(channel.UserId, datum);

        var connected = socket.ServerInit();

        // Lupine: a client that can't reach the socket is sent away after a while, and gets the game connection when it
        // joins again. It can't be switched during the join: since 299.2.5 it leaves when it gets a second transfer init.
        var timeout = _cfg.GetCVar(CVars.TransferHttpFallbackSeconds);
        if (timeout <= 0)
        {
            await connected;
            return;
        }

        var finished = await Task.WhenAny(connected, Task.Delay(TimeSpan.FromSeconds(timeout)));
        if (finished == connected || !await socket.TryAbandon())
        {
            // Connected, or connecting under the API lock as the timeout fired.
            await connected;
            return;
        }

        // Disconnected while waiting: the socket was disposed, as the stock code would have done.
        if (!_onlinePlayers.TryGetValue(channel.UserId, out var current) || current != datum)
            throw new TaskCanceledException();

        Sawmill.Warning($"{channel}: transfer socket not reached in {timeout} s, the next join gets the game connection");
        MarkHttpFailed(channel);
        datum.Mode = TransferChannelMode.WebSocketFailed;
        channel.Disconnect(SocketNotReached);
        throw new TaskCanceledException();
    }

    /// <summary>Lupine: what a client that can't reach the socket is told.</summary>
    internal const string SocketNotReached =
        "Your game could not reach the server's fast file channel. Please join again, it will use the normal connection.";

    /// <summary>Lupine: why an official client leaves when its socket fails: once connected, and while connecting (since 299.2.5).</summary>
    private static readonly string[] SocketFailures = ["Error in transfer socket", "Failed to connect transfer channel"];

    private TransferImplLidgren NewLidgren(INetChannel channel)
    {
        return new TransferImplLidgren(Sawmill, channel, this, _netManager)
        {
            MaxChannelCount = _cfg.GetCVar(CVars.TransferStreamLimit),
        };
    }

    /// <inheritdoc />
    public TransferChannelMode GetMode(NetUserId user)
    {
        return _onlinePlayers.TryGetValue(user, out var player) ? player.Mode : TransferChannelMode.GameConnection;
    }

    private bool IsHttpFailed(INetChannel channel)
    {
        if (!_cfg.GetCVar(CVars.TransferHttpFallbackRemember))
            return false;

        var key = (channel.UserId, channel.RemoteEndPoint?.Address);
        lock (_httpFailed)
        {
            // Lupine: never failed from this address, or expired; offer the socket again.
            if (!_httpFailed.TryGetValue(key, out var until))
                return false;

            if (DateTime.UtcNow >= until)
            {
                _httpFailed.Remove(key);
                return false;
            }

            return true;
        }
    }

    private void MarkHttpFailed(INetChannel channel)
    {
        var minutes = _cfg.GetCVar(CVars.TransferHttpFallbackRememberMinutes);
        var now = DateTime.UtcNow;
        var until = minutes > 0 ? now + TimeSpan.FromMinutes(minutes) : DateTime.MaxValue;

        lock (_httpFailed)
        {
            // Failures are rare; drop the expired ones while here so addresses never looked up again don't pile up.
            foreach (var (key, expiry) in _httpFailed)
            {
                if (now >= expiry)
                    _httpFailed.Remove(key);
            }

            _httpFailed[(channel.UserId, channel.RemoteEndPoint?.Address)] = until;
        }
    }

    internal override void TransferSocketLost(INetChannel channel)
    {
        MarkHttpFailed(channel);
    }

    public event Action ClientHandshakeComplete
    {
        add { }
        remove { }
    }

    private void NetManagerOnDisconnect(object? sender, NetDisconnectedArgs e)
    {
        if (!_onlinePlayers.Remove(e.Channel.UserId, out var player))
            return;

        // Wolfgate: a stock client whose socket errors disconnects itself with this reason; next time it gets the game
        // connection instead of another kick.
        if (player.Mode == TransferChannelMode.WebSocket
            && SocketFailures.Any(reason => e.Reason.Contains(reason, StringComparison.OrdinalIgnoreCase)))
        {
            MarkHttpFailed(e.Channel);
        }

        EndMove(player, false); // Lupine

        Sawmill.Debug("Cleaning up connection for channel {Player} that disconnected", e.Channel);
        player.Impl.Dispose();
    }

    private sealed class Player
    {
        public required BaseTransferImpl Impl;

        /// <summary>Wolfgate: which channel this player's transfers use; see <see cref="IServerTransferStatus"/>.</summary>
        public TransferChannelMode Mode;

        /// <summary>Lupine: set until the client has acknowledged the move to the game connection.</summary>
        public Move? Move;
    }

    /// <summary>Lupine: a player's move to the game connection that isn't over yet.</summary>
    private sealed class Move
    {
        // Asynchronous, so that what waited for it doesn't run inside the message handler.
        public readonly TaskCompletionSource<bool> Done = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public readonly Stopwatch SinceCheck = Stopwatch.StartNew();
        public TimeSpan Waited;
        public int Held;
    }
}
