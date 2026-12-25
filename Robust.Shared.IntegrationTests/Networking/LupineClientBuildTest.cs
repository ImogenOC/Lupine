using System.Linq;
using System.Threading.Tasks;
using Moq;
using NUnit.Framework;
using Robust.Server.Configuration;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Network;
using Robust.Shared.Replays;

namespace Robust.UnitTesting.Shared.Networking;

/// <summary>
/// Lupine: a Lupine client tells the server its build, and nothing about that setting reaches an official client.
/// </summary>
[TestOf(typeof(CVars))]
internal sealed class LupineClientBuildTest : RobustIntegrationTest
{
    [Test]
    public async Task ServerSeesTheBuildOfALupineClient()
    {
        await using var pair = await StartConnectedPair(
            new ServerIntegrationOptions { Pool = false },
            new ClientIntegrationOptions { Pool = false });
        var (client, server) = pair;
        await RunTicksSync(server, client, 5);

        await server.WaitAssertion(() =>
        {
            var config = server.ResolveDependency<IServerNetConfigurationManager>();
            var channel = server.ResolveDependency<IServerNetManager>().Channels.Single();
            Assert.Multiple(() =>
            {
                Assert.That(config.GetClientCVar(channel, CVars.LupineClientBuild), Is.EqualTo(LupineVersion.Build));
                Assert.That(config.GetClientCVar(new Mock<INetChannel>().Object, CVars.LupineClientBuild), Is.Empty,
                    "a client that never sent it, as an official one");
                Assert.That(config.GetCVar(CVars.LupineClientBuild), Is.Empty);
            });
        });
    }

    [Test]
    public async Task OfficialClientsNeverGetTheSetting()
    {
        var server = StartServer(new ServerIntegrationOptions { Pool = false });
        await server.WaitIdleAsync();

        await server.WaitAssertion(() =>
        {
            var config = server.ResolveDependency<INetConfigurationManager>();
            Assert.Multiple(() =>
            {
                Assert.That(config.GetReplicatedVars().Select(v => v.name), Does.Not.Contain(CVars.LupineClientBuild.Name),
                    "sent to every client that joins");

                // The official client fails to load a replay that names a setting it doesn't have.
                var recorded = SharedReplayRecordingManager.GetRecordedCVars(config).ToList();
                Assert.That(recorded, Does.Not.Contain(CVars.LupineClientBuild.Name));
                Assert.That(recorded, Does.Contain(CVars.NetTickrate.Name));
                Assert.That(recorded, Does.Contain(CVars.NetInterp.Name));
            });
        });
    }
}
