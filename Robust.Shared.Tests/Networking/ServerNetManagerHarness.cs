using System.Net;
using System.Net.Sockets;
using Lidgren.Network;
using Moq;
using NUnit.Framework;
using Robust.Shared.Configuration;
using Robust.Shared.IoC;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Network.Messages.Handshake;
using Robust.Shared.Network.Transfer;
using Robust.Shared.Profiling;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Robust.Shared.Tests.Networking;

/// <summary>
/// Lupine: a real <see cref="NetManager"/> as the server on a loopback port, with a bare Lidgren peer as its client, so
/// tests can send what a stock client wouldn't. Serializer and transfer handshakes are mocked.
/// </summary>
internal sealed class ServerNetManagerHarness : IDisposable
{
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(10);

    public readonly NetManager Server = new();
    public readonly ConfigurationManager Config = new();
    public readonly NetClient Client;
    public readonly List<INetChannel> Connected = new();
    public readonly List<string> Disconnected = new();

    /// <summary>What the server waits for before a connection counts as complete.</summary>
    public Task TransferHandshake = Task.CompletedTask;

    /// <summary>Raised for each message the client gets.</summary>
    public event Action? Received;

    /// <summary>As <see cref="Received"/>, with the message, which is only valid during the call.</summary>
    public event Action<NetIncomingMessage>? ReceivedMessage;

    /// <summary>The loopback port the server listens on.</summary>
    public int Port => _port;

    /// <summary>What the server's serializer is set to.</summary>
    public SerializerFloatFlags FloatFlags;

    /// <summary>Errors and warnings the server logged.</summary>
    public readonly List<(LogLevel Level, string Message)> Log = new();

    /// <summary>The loopback port the server listens on.</summary>
    public int Port => _port;

    private readonly int _port;

    public ServerNetManagerHarness(params (string, object)[] cvars)
    {
        _port = FreePort();

        var sawmill = new Mock<ISawmill>();
        sawmill.Setup(s => s.Warning(It.IsAny<string>())).Callback<string>(m => Record(LogLevel.Warning, m));
        sawmill.Setup(s => s.Error(It.IsAny<string>())).Callback<string>(m => Record(LogLevel.Error, m));
        var logManager = new Mock<ILogManager>();
        logManager.Setup(l => l.GetSawmill(It.IsAny<string>())).Returns(sawmill.Object);
        logManager.SetupGet(l => l.RootSawmill).Returns(sawmill.Object);

        var serializer = new Mock<IRobustSerializer>();
        serializer.Setup(s => s.Handshake(It.IsAny<INetChannel>())).Returns(Task.CompletedTask);
        serializer.SetupGet(s => s.FloatFlags).Returns(() => FloatFlags);
        var transfer = new Mock<ITransferManager>();
        transfer.Setup(t => t.ServerHandshake(It.IsAny<INetChannel>())).Returns(() => TransferHandshake);

        var deps = new DependencyCollection();
        deps.RegisterInstance<ILogManager>(logManager.Object);
        deps.RegisterInstance<IGameTiming>(new GameTiming());
        deps.RegisterInstance<IConfigurationManagerInternal>(Config);
        deps.RegisterInstance<IConfigurationManager>(Config);
        deps.RegisterInstance<IRobustSerializer>(serializer.Object);
        deps.RegisterInstance<ITransferManager>(transfer.Object);
        deps.RegisterInstance<IAuthManager>(new Mock<IAuthManager>().Object);
        deps.RegisterInstance<IHWId>(new Mock<IHWId>().Object);
        deps.RegisterInstance<ProfManager>(new ProfManager());
        deps.RegisterInstance<HttpClientHolder>(new HttpClientHolder());
        deps.BuildGraph();
        deps.InjectDependencies(Config);
        Config.Initialize(true);
        Config.LoadCVarsFromType(typeof(CVars));
        Config.SetCVar(CVars.NetPort, _port);
        Config.SetCVar(CVars.NetBindTo, "127.0.0.1");
        Config.SetCVar(CVars.AuthMode, (int) AuthMode.Disabled);
        foreach (var (name, value) in cvars)
        {
            Config.SetCVar(name, value);
        }

        deps.InjectDependencies(Server);
        ((IPostInjectInit) Server).PostInject();
        Server.Initialize(true);
        Server.Connected += (_, args) => Connected.Add(args.Channel);
        Server.Disconnect += (_, args) => Disconnected.Add(args.Reason);

        Client = new NetClient(new NetPeerConfiguration(Config.GetCVar(CVars.NetLidgrenAppIdentifier)));
        Client.Start();
    }

    /// <summary>Starts the server and connects the client, without logging it in.</summary>
    public void Connect()
    {
        Server.StartServer();
        Client.Connect(new IPEndPoint(IPAddress.Loopback, _port));
        PumpUntil(() => Client.ConnectionStatus == NetConnectionStatus.Connected, "the client never connected");
    }

    /// <summary>Sends the login a stock client sends first.</summary>
    public void Login()
    {
        var login = Client.CreateMessage();
        new MsgLoginStart { UserName = "tester" }.WriteToBuffer(login, null!);
        Client.SendMessage(login, NetDeliveryMethod.ReliableOrdered);
    }

    public void ConnectAndLogin()
    {
        Connect();
        Login();
        PumpUntil(() => Connected.Count == 1, "the login never went through");
    }

    /// <summary>Sends messages of a type registered on the server, all with the same content.</summary>
    public void Send<T>(int count = 1, byte[]? content = null) where T : NetMessage
    {
        Assert.That(Server.StringTable.TryFindStringId(typeof(T).Name, out var id));
        for (var i = 0; i < count; i++)
        {
            var message = Client.CreateMessage();
            message.Write((byte) id);
            if (content != null)
                message.Write(content);
            Client.SendMessage(message, NetDeliveryMethod.ReliableOrdered);
        }

        Client.FlushSendQueue();
    }

    /// <summary>Sends a message as a stock client would write it.</summary>
    public void Send(NetMessage message)
    {
        Assert.That(Server.StringTable.TryFindStringId(message.MsgName, out var id));
        var packet = Client.CreateMessage();
        packet.Write((byte) id);
        message.WriteToBuffer(packet, new Mock<IRobustSerializer>().Object);
        Client.SendMessage(packet, NetDeliveryMethod.ReliableOrdered);
        Client.FlushSendQueue();
    }

    /// <summary>Runs the server until something holds, and fails if it doesn't in ten seconds.</summary>
    public void PumpUntil(Func<bool> condition, string failure)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            Pump();
            if (condition())
                return;

            Assert.That(watch.Elapsed, Is.LessThan(Timeout), failure);
            Thread.Sleep(5);
        }
    }

    /// <summary>Runs the server for a while.</summary>
    public void PumpFor(TimeSpan time)
    {
        var watch = Stopwatch.StartNew();
        while (watch.Elapsed < time)
        {
            Pump();
            Thread.Sleep(5);
        }
    }

    private void Pump()
    {
        Server.ProcessPackets();
        while (Client.ReadMessage() is { } message)
        {
            if (message.MessageType == NetIncomingMessageType.Data)
            {
                Received?.Invoke();
                ReceivedMessage?.Invoke(message);
            }

            Client.Recycle(message);
        }
    }

    public void Dispose()
    {
        // Lidgren asserts on an ack that arrives while a peer shuts down, so both ends disconnect first.
        Client.Disconnect("done");
        var watch = Stopwatch.StartNew();
        while ((Client.ConnectionsCount != 0 || Server.IsConnected) && watch.Elapsed < Timeout)
        {
            foreach (var channel in Server.Channels.ToArray())
            {
                channel.Disconnect("done", false);
            }

            Pump();
            Thread.Sleep(5);
        }

        Client.Shutdown("done");
        Server.Shutdown("done");
    }

    internal static int FreePort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint) socket.LocalEndPoint!).Port;
    }

    private void Record(LogLevel level, string message)
    {
        lock (Log)
        {
            Log.Add((level, message));
        }
    }
}
