using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.Configuration;
using Robust.Shared;
using Robust.Shared.Network;
using Robust.Shared.Network.Messages;

namespace Robust.UnitTesting.Shared.Networking;

/// <summary>
/// Lupine: the server keeps a client's setting only if it is of the setting's own type.
/// </summary>
[TestOf(typeof(ServerNetConfigurationManager))]
internal sealed class ReplicatedCVarTypeTest : RobustIntegrationTest
{
    [Test]
    public async Task ValueOfAnotherTypeIsIgnored()
    {
        await using var pair = await StartConnectedPair(
            new ServerIntegrationOptions { Pool = false },
            new ClientIntegrationOptions { Pool = false });
        var (client, server) = pair;
        await RunTicksSync(server, client, 5);

        await client.WaitPost(() => client.ResolveDependency<IClientNetManager>().ClientSendMessage(new MsgConVars
        {
            NetworkedVars =
            [
                (CVars.NetPVSEntityBudget.Name, 71),
                (CVars.NetPVSEntityBudget.Name, "72"),
                (CVars.NetPVSEntityEnterBudget.Name, 73f),
                (CVars.NetInterp.Name, 0),
                ("test.no_such_cvar", 1),
            ],
        }));
        await RunTicksSync(server, client, 5);

        await server.WaitAssertion(() =>
        {
            var config = server.ResolveDependency<IServerNetConfigurationManager>();
            var channel = server.ResolveDependency<IServerNetManager>().Channels.Single();
            Assert.Multiple(() =>
            {
                Assert.That(config.GetClientCVar(channel, CVars.NetPVSEntityBudget), Is.EqualTo(71));
                Assert.That(config.GetClientCVar(channel, CVars.NetPVSEntityEnterBudget),
                    Is.EqualTo(CVars.NetPVSEntityEnterBudget.DefaultValue));
                Assert.That(config.GetClientCVar(channel, CVars.NetInterp), Is.EqualTo(CVars.NetInterp.DefaultValue));
            });
        });
    }
}
