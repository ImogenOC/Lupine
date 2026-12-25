using System.Net;
using System.Security.Cryptography;
using System.Text;
using Lidgren.Network;
using Moq;
using NUnit.Framework;
using Robust.Shared.Asynchronous;
using Robust.Shared.Configuration;
using Robust.Shared.Exceptions;
using Robust.Shared.IoC;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Network.Messages.Handshake;
using Robust.Shared.Network.Transfer;
using Robust.Shared.Profiling;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;
using SpaceWizards.Sodium;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Robust.Shared.Tests.Networking;

/// <summary>
/// Lupine: who can join whom, over loopback and with an auth server of the test's own. The official client is a bare
/// Lidgren peer that reads and writes the login messages as upstream's NetManager does.
/// </summary>
[TestFixture, NonParallelizable]
[TestOf(typeof(LupineHandshake))]
internal sealed class LupineHandshakeTest
{
    private static readonly NetUserId User = new(new Guid("d9f1b6a4-6d3b-4c35-9f5e-3a1f1a7f2c11"));

    private SynchronizationContext? _previousContext;
    private RobustSynchronizationContext _context = default!;

    [SetUp]
    public void SetUp()
    {
        // The game continues its handshakes on the main thread; so does this, whenever it pumps.
        _previousContext = SynchronizationContext.Current;
        _context = new RobustSynchronizationContext(new Mock<IRuntimeLog>().Object);
        SynchronizationContext.SetSynchronizationContext(_context);
    }

    [TearDown]
    public void TearDown()
    {
        SynchronizationContext.SetSynchronizationContext(_previousContext);
    }

    [Test]
    public void LupineClientJoinsWithLogin()
    {
        using var auth = new AuthServer();
        using var server = StartServer(auth);
        using var client = new LupineClient(auth, loggedIn: true);

        client.Connect(server.Port);
        PumpUntil(server, client, () => server.Connected.Count == 1 && client.IsConnected, "the client never joined");

        Assert.Multiple(() =>
        {
            Assert.That(client.Failures, Is.Empty);
            Assert.That(server.Connected[0].UserId, Is.EqualTo(User));
            Assert.That(auth.Joins, Is.EqualTo(1));
        });
    }

    [Test]
    public void LupineClientJoinsWithoutLogin()
    {
        using var auth = new AuthServer();
        using var server = new ServerNetManagerHarness();
        server.Server.StartServer();
        using var client = new LupineClient(auth, loggedIn: false);

        client.Connect(server.Port);
        PumpUntil(server, client, () => server.Connected.Count == 1 && client.IsConnected, "the client never joined");

        Assert.That(client.Failures, Is.Empty);
        Assert.That(auth.Joins, Is.Zero);
    }

    /// <summary>
    /// The official client reads its fields from the start of each message and never looks at the rest.
    /// </summary>
    [Test]
    public void OfficialClientJoinsWithLogin()
    {
        using var auth = new AuthServer();
        using var server = StartServer(auth);
        var received = 0;
        NetEncryption? encryption = null;
        MsgLoginSuccess? success = null;

        server.ReceivedMessage += message =>
        {
            switch (received++)
            {
                case 0:
                    Assert.That(message.ReadBoolean(), Is.False);
                    message.ReadPadBits();
                    var request = new MsgEncryptionRequest();
                    request.ReadFromBuffer(message, null!);
                    Assert.Multiple(() =>
                    {
                        Assert.That(request.VerifyToken, Has.Length.EqualTo(4));
                        Assert.That(request.PublicKey, Is.EqualTo(server.Server.CryptoPublicKey));
                        Assert.That(request.WantHwid, Is.True);
                    });

                    var secret = RandomNumberGenerator.GetBytes(NetManager.SharedKeyLength);
                    encryption = new NetEncryption(secret, isServer: false);
                    var response = server.Client.CreateMessage();
                    new MsgEncryptionResponse
                    {
                        UserId = User.UserId,
                        SealedData = CryptoBox.Seal(secret.Concat(request.VerifyToken).ToArray(), request.PublicKey),
                        LegacyHwid = [],
                    }.WriteToBuffer(response, null!);
                    server.Client.SendMessage(response, NetDeliveryMethod.ReliableOrdered);
                    server.Client.FlushSendQueue();
                    break;

                case 1:
                    Assert.That(encryption!.TryDecrypt(message), Is.True);
                    success = new MsgLoginSuccess();
                    success.ReadFromBuffer(message, null!);
                    break;
            }
        };

        server.Connect();
        var login = server.Client.CreateMessage();
        new MsgLoginStart { UserName = "tester", CanAuth = true, NeedPubKey = true, Encrypt = true }
            .WriteToBuffer(login, null!);
        server.Client.SendMessage(login, NetDeliveryMethod.ReliableOrdered);
        PumpUntil(server, null, () => server.Connected.Count == 1 && success != null, "the official client never joined");

        Assert.Multiple(() =>
        {
            Assert.That(success!.UserData.UserId, Is.EqualTo(User));
            Assert.That(success.UserData.UserName, Is.EqualTo("tester"));
            Assert.That(success.UserData.PatronTier, Is.Null);
            Assert.That(success.Type, Is.EqualTo(LoginType.LoggedIn));
            Assert.That(server.Disconnected, Is.Empty);
        });
    }

    [Test]
    public void OfficialClientJoinsWithoutLogin()
    {
        using var server = new ServerNetManagerHarness();
        MsgLoginSuccess? success = null;
        server.ReceivedMessage += message =>
        {
            if (success != null)
                return;

            Assert.That(message.ReadBoolean(), Is.True);
            message.ReadPadBits();
            success = new MsgLoginSuccess();
            success.ReadFromBuffer(message, null!);
        };

        server.ConnectAndLogin();
        PumpUntil(server, null, () => success != null, "the official client never got its answer");

        Assert.That(success!.UserData.UserName, Is.EqualTo("tester"));
        Assert.That(success.Type, Is.EqualTo(LoginType.Guest));
    }

    /// <summary>What a client puts behind its own login message doesn't matter to the server.</summary>
    [Test]
    public void ServerIgnoresGarbageBehindTheLogin()
    {
        using var server = new ServerNetManagerHarness();
        server.Connect();
        var login = server.Client.CreateMessage();
        new MsgLoginStart { UserName = "tester" }.WriteToBuffer(login, null!);
        login.WritePadBits();
        login.Write("LUPN"u8);
        login.Write(new byte[] { 255, 1, 2, 3 });
        server.Client.SendMessage(login, NetDeliveryMethod.ReliableOrdered);

        PumpUntil(server, null, () => server.Connected.Count == 1, "the login never went through");
    }

    private static IEnumerable<TestCaseData> Refusals()
    {
        var marker = LupineHandshake.Create(LupineVersion.Protocol, LupineVersion.MinProtocol, LupineVersion.Build);
        var newer = (ushort) (LupineVersion.Protocol + 1);
        foreach (var login in new[] { true, false })
        {
            yield return Case("NoMarker", [], LupineHandshake.NotLupine);
            yield return Case("Truncated", marker[..^1], LupineHandshake.NotLupine);
            yield return Case("HeaderOnly", marker[..5], LupineHandshake.NotLupine);
            yield return Case("Garbage", [.. Enumerable.Repeat((byte) 0xA5, 60)], LupineHandshake.NotLupine);
            yield return Case("NewerProtocol", LupineHandshake.Create(newer, newer, "lupine-test"),
                LupineHandshake.OtherProtocol);
            continue;

            TestCaseData Case(string name, byte[] tail, string reason)
            {
                return new TestCaseData(login, tail, reason).SetArgDisplayNames(login ? "Login" : "NoLogin", name);
            }
        }
    }

    [Test]
    [TestCaseSource(nameof(Refusals))]
    public void LupineClientRefuses(bool login, byte[] tail, string reason)
    {
        using var auth = new AuthServer();
        using var server = new OtherServer(login, tail);
        using var client = new LupineClient(auth, login);

        client.Connect(server.Port);
        PumpUntil(null, client, () => client.Failures.Count != 0 && client.IsIdle, "the client never refused", server.Pump);
        // Long enough for a request that was already on its way.
        var watch = Stopwatch.StartNew();
        PumpUntil(null, client, () => watch.ElapsedMilliseconds > 300, "", server.Pump);

        Assert.Multiple(() =>
        {
            Assert.That(client.Failures, Is.EqualTo(new[] { reason }));
            Assert.That(auth.Joins, Is.Zero, "the login token was used for a server that was refused");
            Assert.That(server.Messages, Is.EqualTo(1), "the client answered a server it should refuse");
        });
    }

    private static ServerNetManagerHarness StartServer(AuthServer auth)
    {
        var harness = new ServerNetManagerHarness(
            (CVars.AuthMode.Name, (int) AuthMode.Required),
            (CVars.AuthServer.Name, auth.Url));
        harness.Server.StartServer();
        return harness;
    }

    private void PumpUntil(
        ServerNetManagerHarness? server,
        LupineClient? client,
        Func<bool> condition,
        string failure,
        Action? pump = null)
    {
        var watch = Stopwatch.StartNew();
        while (true)
        {
            server?.PumpFor(TimeSpan.FromMilliseconds(1));
            client?.Net.ProcessPackets();
            pump?.Invoke();
            _context.ProcessPendingTasks();
            if (condition())
                return;

            Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(10)), failure);
            Thread.Sleep(5);
        }
    }

    /// <summary>A real <see cref="NetManager"/> as the client.</summary>
    private sealed class LupineClient : IDisposable
    {
        public readonly NetManager Net = new();
        public readonly List<string> Failures = new();

        public bool IsConnected => Net.ClientConnectState == ClientConnectionState.Connected;
        public bool IsIdle => Net.ClientConnectState == ClientConnectionState.NotConnecting;

        public LupineClient(AuthServer auth, bool loggedIn)
        {
            var logManager = new Mock<ILogManager>();
            logManager.Setup(l => l.GetSawmill(It.IsAny<string>())).Returns(new Mock<ISawmill>().Object);
            logManager.SetupGet(l => l.RootSawmill).Returns(new Mock<ISawmill>().Object);

            var config = new ConfigurationManager();
            var deps = new DependencyCollection();
            deps.RegisterInstance<ILogManager>(logManager.Object);
            deps.RegisterInstance<IGameTiming>(new GameTiming());
            deps.RegisterInstance<IConfigurationManagerInternal>(config);
            deps.RegisterInstance<IConfigurationManager>(config);
            deps.RegisterInstance<IRobustSerializer>(new Mock<IRobustSerializer>().Object);
            deps.RegisterInstance<ITransferManager>(new Mock<ITransferManager>().Object);
            deps.RegisterInstance<IAuthManager>(new AuthManager
            {
                Server = auth.Url,
                Token = loggedIn ? "token" : null,
                UserId = User,
            });
            deps.RegisterInstance<IHWId>(new DummyHWId());
            deps.RegisterInstance<ProfManager>(new ProfManager());
            deps.RegisterInstance<HttpClientHolder>(new HttpClientHolder());
            deps.BuildGraph();
            deps.InjectDependencies(config);
            config.Initialize(false);
            config.LoadCVarsFromType(typeof(CVars));

            deps.InjectDependencies(Net);
            ((IPostInjectInit) Net).PostInject();
            Net.Initialize(false);
            Net.ConnectFailed += (_, args) => Failures.Add(args.Reason);
        }

        public void Connect(int port)
        {
            Net.ClientConnect("127.0.0.1", port, "tester");
        }

        public void Dispose()
        {
            // As in the server's harness: disconnect before shutting down.
            Net.ServerChannel?.Disconnect("done");
            var watch = Stopwatch.StartNew();
            while (Net.IsConnected && watch.Elapsed < TimeSpan.FromSeconds(10))
            {
                Net.ProcessPackets();
                Thread.Sleep(5);
            }

            Net.Shutdown("done");
        }
    }

    /// <summary>
    /// Answers a login as upstream's server does, with something of the test's choice behind the message.
    /// </summary>
    private sealed class OtherServer : IDisposable
    {
        private readonly bool _login;
        private readonly byte[] _tail;
        private readonly NetServer _peer;

        /// <summary>Messages the client has sent.</summary>
        public int Messages;

        public int Port => _peer.Port;

        public OtherServer(bool login, byte[] tail)
        {
            _login = login;
            _tail = tail;
            _peer = new NetServer(new NetPeerConfiguration(CVars.NetLidgrenAppIdentifier.DefaultValue)
            {
                LocalAddress = IPAddress.Loopback,
            });
            _peer.Start();
        }

        public void Pump()
        {
            while (_peer.ReadMessage() is { } message)
            {
                if (message.MessageType == NetIncomingMessageType.Data && Messages++ == 0)
                    Answer(message.SenderConnection!);

                _peer.Recycle(message);
            }
        }

        private void Answer(NetConnection connection)
        {
            var answer = _peer.CreateMessage();
            answer.Write(!_login);
            answer.WritePadBits();
            if (_login)
            {
                new MsgEncryptionRequest
                {
                    VerifyToken = [1, 2, 3, 4],
                    PublicKey = new byte[CryptoBox.PublicKeyBytes],
                    WantHwid = true,
                }.WriteToBuffer(answer, null!);
            }
            else
            {
                new MsgLoginSuccess { UserData = new NetUserData(User, "tester"), Type = LoginType.Guest }
                    .WriteToBuffer(answer, null!);
            }

            if (_tail.Length > 0)
            {
                answer.WritePadBits();
                answer.Write(_tail);
            }

            _peer.SendMessage(answer, connection, NetDeliveryMethod.ReliableOrdered);
            _peer.FlushSendQueue();
        }

        public void Dispose()
        {
            var watch = Stopwatch.StartNew();
            while (_peer.ConnectionsCount != 0 && watch.Elapsed < TimeSpan.FromSeconds(10))
            {
                foreach (var connection in _peer.Connections)
                {
                    connection.Disconnect("done");
                }

                Pump();
                Thread.Sleep(5);
            }

            _peer.Shutdown("done");
        }
    }

    /// <summary>Accepts every login and counts them.</summary>
    private sealed class AuthServer : IDisposable
    {
        private readonly HttpListener _listener = new();
        private int _joins;

        public string Url { get; }

        /// <summary>How often a client has used its login token.</summary>
        public int Joins => Volatile.Read(ref _joins);

        public AuthServer()
        {
            Url = $"http://127.0.0.1:{ServerNetManagerHarness.FreePort()}/";
            _listener.Prefixes.Add(Url);
            _listener.Start();
            Task.Run(Listen);
        }

        private async Task Listen()
        {
            while (true)
            {
                HttpListenerContext context;
                try
                {
                    context = await _listener.GetContextAsync();
                }
                catch (Exception) when (!_listener.IsListening)
                {
                    return;
                }

                if (context.Request.Url!.AbsolutePath == "/api/session/join")
                {
                    Interlocked.Increment(ref _joins);
                }
                else
                {
                    context.Response.ContentType = "application/json";
                    context.Response.OutputStream.Write(Encoding.UTF8.GetBytes(
                        $$"""
                        {
                            "isValid": true,
                            "userData": { "userName": "tester", "userId": "{{User.UserId}}", "createdTime": "2020-01-01T00:00:00Z" },
                            "connectionData": { "hwids": [], "trust": 0.5 }
                        }
                        """));
                }

                context.Response.Close();
            }
        }

        public void Dispose()
        {
            _listener.Close();
        }
    }
}
