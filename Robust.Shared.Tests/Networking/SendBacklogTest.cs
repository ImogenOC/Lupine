using Lidgren.Network;
using NUnit.Framework;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace Robust.Shared.Tests.Networking;

/// <summary>
/// Lupine: a client that leaves messages waiting for net.send_backlog_timeout is disconnected, and one that takes them
/// late is not.
/// </summary>
[TestFixture, NonParallelizable]
internal sealed class SendBacklogTest
{
    private const int Timeout = 2;

    [Test]
    public void ClientThatTakesNothingIsDisconnected()
    {
        using var harness = Start();
        // Nothing the client sends arrives, its acknowledgements included.
        harness.Client.Configuration.SimulatedLoss = 1;
        SendMany(harness);

        harness.PumpUntil(() => harness.Disconnected.Count == 1, "a client that takes nothing was kept");
        Assert.That(harness.Log.Count(l => l.Message.Contains("waiting to be sent")), Is.EqualTo(1));
    }

    [Test]
    public void ClientThatCatchesUpStays()
    {
        using var harness = Start();
        harness.Client.Configuration.SimulatedLoss = 1;
        SendMany(harness);
        harness.PumpFor(TimeSpan.FromSeconds(1));
        harness.Client.Configuration.SimulatedLoss = 0;

        harness.PumpFor(TimeSpan.FromSeconds(Timeout + 2));
        Assert.That(harness.Disconnected, Is.Empty);
    }

    private static void SendMany(ServerNetManagerHarness harness)
    {
        for (var i = 0; i < 500; i++)
        {
            harness.Server.ServerSendMessage(new BacklogTestMessage(), harness.Connected[0]);
        }
    }

    private static ServerNetManagerHarness Start()
    {
        var harness = new ServerNetManagerHarness((CVars.NetSendBacklogTimeout.Name, Timeout));
        harness.Server.RegisterNetMessage<BacklogTestMessage>();
        harness.ConnectAndLogin();
        return harness;
    }

    private sealed class BacklogTestMessage : NetMessage
    {
        public override MsgGroups MsgGroup => MsgGroups.Command;

        public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer)
        {
        }

        public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer)
        {
            buffer.Write(new byte[100]);
        }
    }
}
