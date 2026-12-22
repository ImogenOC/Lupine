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

    [Test]
    public void ConnectionThatNeverLogsInIsDisconnected()
    {
        using var harness = new ServerNetManagerHarness((CVars.NetLoginTimeout.Name, 1f));
        harness.Connect();
        harness.PumpUntil(() => harness.Client.ConnectionStatus == NetConnectionStatus.Disconnected,
            "a connection that never logged in was kept");
        Assert.That(harness.Server.IsConnected, Is.False);
    }

    /// <summary>
    /// A login that arrived in time counts however late the server gets to it, and one that is through has no limit.
    /// </summary>
    [Test]
    public void LoginHandledLateIsAccepted()
    {
        using var harness = new ServerNetManagerHarness((CVars.NetLoginTimeout.Name, 1f));
        harness.Connect();
        harness.Login();
        harness.Client.FlushSendQueue();
        Thread.Sleep(1500);
        harness.PumpUntil(() => harness.Connected.Count == 1, "a login that arrived in time was refused");
        harness.PumpFor(TimeSpan.FromSeconds(1.5));
        Assert.That(harness.Disconnected, Is.Empty);
    }
}
