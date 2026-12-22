using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.Console;
using Robust.Shared.Console;
using Robust.Shared.Network;
using Robust.Shared.Network.Messages;

namespace Robust.UnitTesting.Server.Console;

/// <summary>
/// Lupine: the server builds the command list once and sends it once per connection.
/// </summary>
[TestOf(typeof(ServerConsoleHost))]
public sealed class CommandListTest : RobustIntegrationTest
{
    [Test]
    public async Task ListIsBuiltOnceAndSentOnce()
    {
        await using var pair = await StartConnectedPair(
            new ServerIntegrationOptions { Pool = false },
            new ClientIntegrationOptions { Pool = false });
        var (client, server) = pair;
        await RunTicksSync(server, client, 5);

        var host = (ServerConsoleHost) server.ResolveDependency<IServerConsoleHost>();
        var clientHost = client.ResolveDependency<IConsoleHost>();
        var clientNet = client.ResolveDependency<IClientNetManager>();
        Assert.That(host.CommandListBuilds, Is.EqualTo(1), "a client asks for the list as it connects");
        Assert.That(clientHost.AvailableCommands.ContainsKey("sudo"), "the client never got the list");

        // A client that gets the list a second time logs an error for every command in it, which fails the test.
        await client.WaitPost(() =>
        {
            for (var i = 0; i < 5; i++)
            {
                clientNet.ClientSendMessage(new MsgConCmdReg());
            }
        });

        await RunTicksSync(server, client, 5);
        Assert.That(host.CommandListBuilds, Is.EqualTo(1));

        // A command registered later is in the list the next connection gets.
        await server.WaitPost(() => host.RegisterCommand("commandlisttest", "", "", (_, _, _) => { }));
        var second = StartClient(new ClientIntegrationOptions { Pool = false });
        await ConnectClient(server, second);
        await RunTicksSync(server, second, 10);

        Assert.That(host.CommandListBuilds, Is.EqualTo(2));
        Assert.That(second.ResolveDependency<IConsoleHost>().AvailableCommands.ContainsKey("commandlisttest"));
    }
}
