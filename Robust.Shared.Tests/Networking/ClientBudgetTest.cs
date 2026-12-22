using System.Diagnostics;
using Lidgren.Network;
using NUnit.Framework;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace Robust.Shared.Tests.Networking;

/// <summary>
/// Lupine: what a client may send and how much time it may take, with the default limits and what stays within them.
/// </summary>
[TestFixture, TestOf(typeof(ClientBudget)), NonParallelizable]
internal sealed class ClientBudgetTest
{
    private static readonly ClientBudgetLimits Defaults = new()
    {
        Messages = CVars.NetClientBudgetMessages.DefaultValue,
        Bytes = CVars.NetClientBudgetBytes.DefaultValue,
        TransferBytes = CVars.NetClientBudgetTransferBytes.DefaultValue,
        Seconds = CVars.NetClientBudgetTime.DefaultValue,
        BurstSeconds = CVars.NetClientBudgetBurst.DefaultValue,
        MessageBytes = CVars.NetClientMessageMaxBytes.DefaultValue,
    };

    private static long Ticks(double seconds) => (long) (seconds * Stopwatch.Frequency);

    /// <summary>Adds messages spread evenly over a time; returns the first limit they go over.</summary>
    private static ClientLimit Run(ref ClientBudget budget, double from, double seconds, int messages, int bytes, double each)
    {
        for (var i = 0; i < messages; i++)
        {
            var now = Ticks(from + seconds * i / messages);
            var limit = budget.AddMessage(now, bytes, false, Defaults);
            if (limit == ClientLimit.None)
                limit = budget.AddTime(now, Ticks(each), Defaults);
            if (limit != ClientLimit.None)
                return limit;
        }

        return ClientLimit.None;
    }

    [Test]
    public void SteadyPlayStaysWithin()
    {
        var budget = new ClientBudget();
        // Ten minutes of 120 messages a second of 200 bytes and 0.1 ms, which is several times what a stock client does.
        Assert.That(Run(ref budget, 1, 600, 600 * 120, 200, 0.000_1), Is.EqualTo(ClientLimit.None));
    }

    [Test]
    [TestCase(25)] // net.connection_timeout: a line that hangs any longer drops the connection.
    [TestCase(60)] // The server itself standing still, while its network thread keeps connections up.
    public void EverythingSentDuringAHangStaysWithin(int seconds)
    {
        var budget = new ClientBudget();
        Assert.That(Run(ref budget, 1, 60, 60 * 60, 200, 0.000_1), Is.EqualTo(ClientLimit.None));
        // All of it arrives in the same instant.
        Assert.That(Run(ref budget, 61 + seconds, 0, seconds * 60, 200, 0.000_1), Is.EqualTo(ClientLimit.None));
    }

    [Test]
    public void AFewSlowCommandsStayWithin()
    {
        var budget = new ClientBudget();
        for (var i = 0; i < 5; i++)
        {
            Assert.That(budget.AddTime(Ticks(1 + i), Ticks(20), Defaults), Is.EqualTo(ClientLimit.None));
        }
    }

    [Test]
    public void FloodsGoOver()
    {
        var budget = new ClientBudget();
        Assert.That(Run(ref budget, 1, 10, 20_000, 10, 0), Is.EqualTo(ClientLimit.Messages));
        budget = new ClientBudget();
        Assert.That(Run(ref budget, 1, 10, 1000, 100_000, 0), Is.EqualTo(ClientLimit.Bytes));
        budget = new ClientBudget();
        Assert.That(Run(ref budget, 1, 10, 1000, 10, 0.01), Is.EqualTo(ClientLimit.Time));
    }

    [Test]
    public void TransfersOnlyCountTheirBytes()
    {
        var budget = new ClientBudget();
        for (var i = 0; i < 10_000; i++)
        {
            Assert.That(budget.AddMessage(Ticks(1), 16384, true, Defaults), Is.EqualTo(ClientLimit.None));
        }

        Assert.That(budget.Messages, Is.Zero);
        Assert.That(budget.Bytes, Is.Zero);
        Assert.That(budget.AddMessage(Ticks(1), 300_000_000, true, Defaults), Is.EqualTo(ClientLimit.Transfer));
    }

    [Test]
    [TestCase(2 * 1024 * 1024, false)] // Twice the largest picture or body art Wolfgate has clients send.
    [TestCase(4 * 1024 * 1024 + 1, true)]
    public void OneMessageHasALimitOnItsSize(int bytes, bool over)
    {
        var budget = new ClientBudget();
        Assert.That(budget.AddMessage(Ticks(1), bytes, false, Defaults),
            Is.EqualTo(over ? ClientLimit.Size : ClientLimit.None));
    }

    [Test]
    public void ZeroTurnsALimitOff()
    {
        var off = new ClientBudgetLimits { BurstSeconds = 1 };
        var budget = new ClientBudget();
        Assert.That(budget.AddMessage(Ticks(1), int.MaxValue, false, off), Is.EqualTo(ClientLimit.None));
        Assert.That(budget.AddTime(Ticks(1), Ticks(10), off), Is.EqualTo(ClientLimit.None));
    }

    [Test]
    public void ALimitTurnedOnLaterStartsFromNothing()
    {
        var limits = new ClientBudgetLimits { BurstSeconds = 1 };
        var budget = new ClientBudget();
        for (var i = 0; i < 1000; i++)
        {
            budget.AddMessage(Ticks(1 + i), 1000, i % 2 == 0, limits);
            budget.AddTime(Ticks(1 + i), Ticks(0.4), limits);
        }

        limits.Messages = 10;
        limits.Bytes = 10_000;
        limits.TransferBytes = 10_000;
        limits.Seconds = 0.5;
        Assert.That(budget.AddMessage(Ticks(1001), 1000, false, limits), Is.EqualTo(ClientLimit.None));
        Assert.That(budget.AddMessage(Ticks(1001), 1000, true, limits), Is.EqualTo(ClientLimit.None));
        Assert.That(budget.AddTime(Ticks(1001), Ticks(0.1), limits), Is.EqualTo(ClientLimit.None));
    }

    [Test]
    public void OnlyLogsByDefault()
    {
        var handled = 0;
        using var harness = Start(false, () => handled++);
        harness.Send<BudgetTestMessage>(100);
        harness.PumpUntil(() => handled == 100, "a message was dropped");

        Assert.That(harness.Disconnected, Is.Empty);
        Assert.That(harness.Log.Count(l => l.Message.Contains("budget")), Is.EqualTo(1), "one line a minute");
    }

    [Test]
    public void EnforcedDisconnectsAndDropsTheRest()
    {
        var handled = 0;
        using var harness = Start(true, () => handled++);
        harness.Send<BudgetTestMessage>(100);
        harness.PumpUntil(() => harness.Disconnected.Count == 1, "the client was not disconnected");

        Assert.That(handled, Is.InRange(1, 20));
        Assert.That(harness.Log.Count(l => l.Message.Contains("budget")), Is.EqualTo(1));
    }

    private static ServerNetManagerHarness Start(bool enforce, Action handler)
    {
        var harness = new ServerNetManagerHarness(
            (CVars.NetClientBudgetEnforce.Name, enforce),
            (CVars.NetClientBudgetMessages.Name, 1),
            (CVars.NetClientBudgetBurst.Name, 20f));
        harness.Server.RegisterNetMessage<BudgetTestMessage>(_ => handler());
        harness.ConnectAndLogin();
        return harness;
    }

    private sealed class BudgetTestMessage : NetMessage
    {
        public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer)
        {
        }

        public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer)
        {
        }
    }
}
