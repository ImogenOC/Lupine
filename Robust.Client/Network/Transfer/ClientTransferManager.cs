using System;
using System.IO;
using System.Threading.Tasks;
using Robust.Shared;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Network.Messages.Transfer;
using Robust.Shared.Network.Transfer;

namespace Robust.Client.Network.Transfer;

internal sealed class ClientTransferManager : BaseTransferManager, ITransferManager
{
    private readonly IClientNetManager _netManager;
    private readonly IConfigurationManager _cfg;
    private readonly ITaskManager _taskManager; // Lupine
    private BaseTransferImpl? _transferImpl;
    private INetChannel? _transferChannel;

    /// <summary>
    /// Lupine: whether the server has let us in, which it does once we have the files it sends first. Read from the
    /// socket's threads.
    /// </summary>
    private volatile bool _joined;

    /// <summary>Lupine: we asked the server to go on over the game connection and it hasn't answered yet.</summary>
    private bool _switching;

    public event Action? ClientHandshakeComplete;

    internal ClientTransferManager(
        IClientNetManager netManager,
        ILogManager logManager,
        ITaskManager taskManager,
        IConfigurationManager cfg)
        : base(logManager, NetMessageAccept.Client, taskManager)
    {
        _netManager = netManager;
        _cfg = cfg;
        _taskManager = taskManager;
    }

    public Stream StartTransfer(INetChannel channel, TransferStartInfo startInfo)
    {
        if (_transferImpl == null)
            throw new InvalidOperationException("Not connected yet!");

        if (channel != _netManager.ServerChannel)
            throw new InvalidOperationException("Invalid channel!");

        return _transferImpl.StartTransfer(startInfo);
    }

    public void Initialize()
    {
        _netManager.RegisterNetMessage<MsgTransferInit>(RxTransferInit, NetMessageAccept.Client | NetMessageAccept.Handshake);
        _netManager.RegisterNetMessage<MsgTransferAckInit>();
        _netManager.RegisterNetMessage<MsgTransferData>(RxTransferData, NetMessageAccept.Client | NetMessageAccept.Handshake);
        _netManager.Disconnect += OnNetDisconnect;
    }

    private void OnNetDisconnect(object? sender, NetDisconnectedArgs e)
    {
        _transferImpl?.Dispose();
        _transferImpl = null;
        _joined = false; // Lupine
        _switching = false;
        _transferChannel = null;
    }

    /// <summary>Lupine: from here on, losing the transfer socket no longer ends the connection.</summary>
    internal void SetJoined()
    {
        _joined = true;
    }

    /// <summary>
    /// Lupine: runs on the socket's threads. Until we are in, disconnect as the official client does: the server would
    /// wait for files that can't arrive, and the reason makes the next join use the game connection. Afterwards stay, and
    /// ask the server to send files over the game connection.
    /// </summary>
    internal override void TransferSocketLost(INetChannel channel)
    {
        if (!_joined)
        {
            channel.Disconnect("Error in transfer socket");
            return;
        }

        _taskManager.RunOnMainThread(() => RequestGameConnection(channel));
    }

    private void RequestGameConnection(INetChannel channel)
    {
        // Reading and sending can both report the loss, and we may have left or joined again since.
        if (_switching
            || _transferImpl is not ClientTransferImplWebSocket
            || channel != _netManager.ServerChannel
            || !channel.IsConnected)
        {
            return;
        }

        _switching = true;

        // Only a client that lost its socket sends this without being asked. The answer is an init without a socket.
        _netManager.ClientSendMessage(new MsgTransferAckInit());
    }

    private async void RxTransferInit(MsgTransferInit message)
    {
        // Lupine: the answer to RequestGameConnection. The join handshake is long over and must not complete twice.
        if (_switching && message.HttpInfo == null)
        {
            _switching = false;
            _transferImpl?.Dispose();
            _transferImpl = new TransferImplLidgren(Sawmill, message.MsgChannel, this, _netManager);
            await _transferImpl.ClientInit(default);
            Sawmill.Info("File transfers go over the game connection from now on.");
            return;
        }

        if (_transferChannel == message.MsgChannel)
        {
            message.MsgChannel.Disconnect("Transfer channel already initialized");
            return;
        }

        // Left over if a previous connection failed during the handshake.
        _transferImpl?.Dispose();

        BaseTransferImpl impl;
        if (message.HttpInfo is { } httpInfo)
        {
            impl = new ClientTransferImplWebSocket(
                httpInfo,
                Sawmill,
                this,
                message.MsgChannel,
                _cfg.GetCVar(CVars.TransferArtificialDelay));
        }
        else
        {
            impl = new TransferImplLidgren(Sawmill, message.MsgChannel, this, _netManager);
        }

        _transferImpl = impl;
        _transferChannel = message.MsgChannel;

        try
        {
            await impl.ClientInit(default);
        }
        catch (Exception e)
        {
            // Got disposed while connecting.
            if (_transferImpl != impl)
                return;

            Sawmill.Error($"Error connecting transfer channel: {e}");
            message.MsgChannel.Disconnect("Failed to connect transfer channel");
            return;
        }

        if (_transferImpl != impl)
            return;

        ClientHandshakeComplete?.Invoke();
    }

    private void RxTransferData(MsgTransferData message)
    {
        if (_transferImpl is not TransferImplLidgren lidgren)
        {
            message.MsgChannel.Disconnect("Not lidgren");
            return;
        }

        lidgren.ReceiveData(message);
    }

    public Task ServerHandshake(INetChannel channel)
    {
        throw new NotSupportedException();
    }
}
