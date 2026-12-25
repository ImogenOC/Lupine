using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Text.Json.Nodes;
using Moq;
using NUnit.Framework;
using Robust.Server.Player;
using Robust.Server.ServerStatus;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.IoC;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Robust.UnitTesting.Server.ServerStatus;

/// <summary>
/// Lupine: /info and /status say which client build the server needs, next to everything upstream puts there.
/// </summary>
[TestFixture, NonParallelizable]
[TestOf(typeof(StatusHost))]
internal sealed class LupineStatusTest
{
    private const string EngineVersion = "1.2.3";

    private StatusHost _host = default!;
    private HttpClient _http = default!;

    [SetUp]
    public void SetUp()
    {
        var port = FreePort();

        var logManager = new Mock<ILogManager>();
        logManager.Setup(l => l.GetSawmill(It.IsAny<string>())).Returns(new Mock<ISawmill>().Object);
        logManager.SetupGet(l => l.RootSawmill).Returns(new Mock<ISawmill>().Object);
        var net = new Mock<IServerNetManager>();
        net.SetupGet(n => n.Auth).Returns(AuthMode.Required);
        net.SetupGet(n => n.CryptoPublicKey).Returns(new byte[32]);
        var players = new Mock<IPlayerManager>();
        players.SetupGet(p => p.PlayerCount).Returns(7);

        var config = new ConfigurationManager();
        var deps = new DependencyCollection();
        deps.RegisterInstance<ILogManager>(logManager.Object);
        deps.RegisterInstance<IGameTiming>(new GameTiming());
        deps.RegisterInstance<IConfigurationManager>(config);
        deps.RegisterInstance<IServerNetManager>(net.Object);
        deps.RegisterInstance<IPlayerManager>(players.Object);
        deps.BuildGraph();
        deps.InjectDependencies(config);
        config.Initialize(true);
        config.LoadCVarsFromType(typeof(CVars));
        config.SetCVar(CVars.StatusBind, $"127.0.0.1:{port}");
        config.SetCVar(CVars.GameHostName, "Test server");
        config.SetCVar(CVars.BuildEngineVersion, EngineVersion);
        config.SetCVar(CVars.BuildDownloadUrl, "http://localhost/client.zip");

        _host = new StatusHost();
        deps.InjectDependencies(_host);
        _host.Start();
        _http = new HttpClient { BaseAddress = new Uri($"http://127.0.0.1:{port}/") };
    }

    [TearDown]
    public void TearDown()
    {
        // Null if the set-up failed, whose own error is the one to show.
        _http?.Dispose();
        _host?.Dispose();
    }

    [Test]
    public async Task InfoNamesTheBuild()
    {
        var info = await Get("info");

        AssertLupine(info);
        Assert.Multiple(() =>
        {
            Assert.That((string?) info["build"]!["engine_version"], Is.EqualTo(EngineVersion),
                "official launchers look this version up");
            Assert.That((string?) info["auth"]!["mode"], Is.EqualTo("Required"));
            Assert.That(info.ContainsKey("connect_address"));
        });
    }

    [Test]
    public async Task StatusNamesTheBuild()
    {
        var status = await Get("status");

        AssertLupine(status);
        Assert.Multiple(() =>
        {
            Assert.That((string?) status["name"], Is.EqualTo("Test server"));
            Assert.That((int?) status["players"], Is.EqualTo(7));
        });
    }

    [Test]
    [TestCase("info")]
    [TestCase("status")]
    public async Task ContentCannotChangeTheBuild(string path)
    {
        _host.OnInfoRequest += Change;
        _host.OnStatusRequest += Change;

        var json = await Get(path);
        AssertLupine(json);
        Assert.That((string?) json["other"], Is.EqualTo("kept"));
        return;

        static void Change(JsonNode node)
        {
            node["lupine"] = "changed";
            node["other"] = "kept";
        }
    }

    private static void AssertLupine(JsonObject json)
    {
        Assert.That(json["lupine"]?.GetValueKind(), Is.EqualTo(JsonValueKind.Object));
        var lupine = json["lupine"]!.AsObject();
        Assert.Multiple(() =>
        {
            Assert.That((string?) lupine["build"], Is.EqualTo(LupineVersion.Build));
            Assert.That((int?) lupine["protocol"], Is.EqualTo(LupineVersion.Protocol));
            Assert.That((int?) lupine["min_protocol"], Is.EqualTo(LupineVersion.MinProtocol));
            Assert.That(lupine, Has.Count.EqualTo(3));
        });
    }

    private async Task<JsonObject> Get(string path)
    {
        return JsonNode.Parse(await _http.GetStringAsync(path))!.AsObject();
    }

    private static int FreePort()
    {
        using var socket = new Socket(AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        socket.Bind(new IPEndPoint(IPAddress.Loopback, 0));
        return ((IPEndPoint) socket.LocalEndPoint!).Port;
    }
}
