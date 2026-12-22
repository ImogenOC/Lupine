using Lidgren.Network;
using NUnit.Framework;

namespace Robust.Shared.Tests.Networking;

/// <summary>
/// Lupine: connections that leave or stall before their handshake is complete.
/// </summary>
[TestFixture, NonParallelizable]
internal sealed class HandshakeLimitTest
{
    /// <summary>
    /// A handshake that completes after its client has left doesn't connect it.
    /// </summary>
    [Test]
    public void HandshakeOfAClosedChannelIsIgnored()
    {
        var transfer = new TaskCompletionSource();
        using var harness = new ServerNetManagerHarness();
        harness.TransferHandshake = transfer.Task;
        harness.Connect();
        harness.Login();
        harness.PumpUntil(() => harness.Server.ChannelCount == 1, "the login never went through");

        harness.Client.Disconnect("bye");
        harness.PumpUntil(() => harness.Disconnected.Count == 1, "the client never left");

        transfer.SetResult();
        harness.PumpFor(TimeSpan.FromSeconds(0.2));
        Assert.That(harness.Connected, Is.Empty);
    }

    [Test]
    public void HandshakeOfAnOpenChannelConnects()
    {
        var transfer = new TaskCompletionSource();
        using var harness = new ServerNetManagerHarness();
        harness.TransferHandshake = transfer.Task;
        harness.Connect();
        harness.Login();
        harness.PumpUntil(() => harness.Server.ChannelCount == 1, "the login never went through");
        Assert.That(harness.Connected, Is.Empty);

        transfer.SetResult();
        harness.PumpUntil(() => harness.Connected.Count == 1, "the handshake was ignored");
    }
}
