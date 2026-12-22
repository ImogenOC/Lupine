using Lidgren.Network;
using NUnit.Framework;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace Robust.Shared.Tests.Networking;

/// <summary>
/// Lupine: a client that acknowledges nothing for net.send_backlog_timeout is disconnected, and one that takes messages
/// late or slowly is not.
/// </summary>
[TestFixture, NonParallelizable]
internal sealed class SendBacklogTest
{
    private const int Timeout = 2;

    [Test]
    [TestCase(0)]
    [TestCase(14)] // Any channel counts, not only the one everything uses by default.
    public void ClientThatTakesNothingIsDisconnected(int channel)
    {
        using var harness = Start();
        // Nothing the client sends arrives, its acknowledgements included.
        harness.Client.Configuration.SimulatedLoss = 1;
        SendMany(harness, 500, channel);

        harness.PumpUntil(() => harness.Disconnected.Count == 1, "a client that takes nothing was kept");
        Assert.That(harness.Log.Count(l => l.Message.Contains("acknowledged none")), Is.EqualTo(1));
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

    /// <summary>
    /// A slow line that is busy for much longer than the limit, but acknowledges what it gets.
    /// </summary>
    [Test]
    public void ClientThatIsSlowStays()
    {
        const int messages = 2500;
        using var harness = Start();
        harness.Client.Configuration.SimulatedMinimumLatency = 0.15f;
        var received = 0;
        harness.Received += () => received++;
        SendMany(harness, messages);

        harness.PumpFor(TimeSpan.FromSeconds(Timeout * 2));
        Assert.That(received, Is.LessThan(messages), "everything arrived too soon for the test to mean anything");
        harness.PumpUntil(() => received >= messages, "not everything arrived");
        Assert.That(harness.Disconnected, Is.Empty);
    }

    private static void SendMany(ServerNetManagerHarness harness, int count = 500, int channel = 0)
    {
        for (var i = 0; i < count; i++)
        {
            harness.Server.ServerSendMessage(new BacklogTestMessage { Channel = channel }, harness.Connected[0]);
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
        public int Channel;

        public override MsgGroups MsgGroup => MsgGroups.Command;
        public override NetDeliveryMethod DeliveryMethod => NetDeliveryMethod.ReliableOrdered;
        public override int SequenceChannel => Channel;

        public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer)
        {
        }

        public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer)
        {
            buffer.Write(new byte[100]);
        }
    }
}
