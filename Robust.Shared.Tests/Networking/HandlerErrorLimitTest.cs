using Lidgren.Network;
using Moq;
using NUnit.Framework;
using Robust.Shared.Exceptions;
using Robust.Shared.IoC;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace Robust.Shared.Tests.Networking;

/// <summary>
/// Lupine: exceptions that one client's messages cause are logged up to a limit, and a limited number is kept.
/// </summary>
[TestFixture, NonParallelizable]
internal sealed class HandlerErrorLimitTest
{
    private const int Limit = 5;

    [Test]
    public void LoggingStopsAtTheLimit()
    {
        var handled = 0;
        using var harness = Start(false, () => handled++);
        harness.Send<ErrorTestMessage>(Limit * 10);
        harness.PumpUntil(() => handled == Limit * 10, "a message was dropped");

        Assert.Multiple(() =>
        {
            Assert.That(harness.Disconnected, Is.Empty);
            Assert.That(harness.Log.Count(l => l.Level == LogLevel.Error), Is.EqualTo(Limit));
            Assert.That(harness.Log.Count(l => l.Message.Contains("not logging the rest")), Is.EqualTo(1));
        });
    }

    [Test]
    public void EnforcedDisconnects()
    {
        var handled = 0;
        using var harness = Start(true, () => handled++);
        harness.Send<ErrorTestMessage>(Limit * 10);
        harness.PumpUntil(() => harness.Disconnected.Count == 1, "the client was not disconnected");

        Assert.That(handled, Is.EqualTo(Limit + 1));
    }

    /// <summary>A packet that throws before it gets to a handler doesn't take the ones after it along.</summary>
    [Test]
    public void OtherPacketsOfTheBatchAreHandled()
    {
        var handled = 0;
        using var harness = new ServerNetManagerHarness();
        harness.Server.RegisterNetMessage<ErrorTestMessage>(_ => handled++);
        harness.Server.RegisterNetMessage<UncreatableMessage>(_ => { });
        harness.ConnectAndLogin();

        UncreatableMessage.Throw = true;
        try
        {
            harness.Send<UncreatableMessage>();
            harness.Send<ErrorTestMessage>(3);
            Thread.Sleep(200); // So that they are read together.
            harness.PumpUntil(() => handled == 3, "packets after the one that threw were lost");
        }
        finally
        {
            UncreatableMessage.Throw = false;
        }

        Assert.That(harness.Disconnected, Is.Empty);
        Assert.That(harness.Log.Count(l => l.Level == LogLevel.Error), Is.EqualTo(1));
    }

    [Test]
    public void RuntimeLogKeepsTheLastOnes()
    {
        var logManager = new Mock<ILogManager>();
        logManager.Setup(l => l.GetSawmill(It.IsAny<string>())).Returns(new Mock<ISawmill>().Object);
        var deps = new DependencyCollection();
        deps.RegisterInstance<ILogManager>(logManager.Object);
        deps.BuildGraph();
        var log = new RuntimeLog();
        deps.InjectDependencies(log);
        ((IPostInjectInit) log).PostInject();

        log.LogException(new InvalidOperationException("first of all"));
        for (var i = 0; i < RuntimeLog.MaxKept + 9; i++)
        {
            log.LogException(i % 2 == 0 ? new ArgumentException($"number {i}.") : new FormatException($"number {i}."));
        }

        var text = log.Display();
        Assert.Multiple(() =>
        {
            Assert.That(log.ExceptionCount, Is.EqualTo(RuntimeLog.MaxKept + 10));
            Assert.That(text.Split("Message: "), Has.Length.EqualTo(RuntimeLog.MaxKept + 1));
            Assert.That(text, Does.Not.Contain("first of all"));
            Assert.That(text, Does.Not.Contain("number 8."));
            Assert.That(text, Does.Contain("number 9."));
            Assert.That(text, Does.Contain($"number {RuntimeLog.MaxKept + 8}."));
        });
    }

    /// <summary>Parallel jobs log exceptions from several threads at once.</summary>
    [Test]
    public void RuntimeLogTakesExceptionsFromSeveralThreads()
    {
        const int count = RuntimeLog.MaxKept * 10;
        var logManager = new Mock<ILogManager>();
        logManager.Setup(l => l.GetSawmill(It.IsAny<string>())).Returns(new Mock<ISawmill>().Object);
        var deps = new DependencyCollection();
        deps.RegisterInstance<ILogManager>(logManager.Object);
        deps.BuildGraph();
        var log = new RuntimeLog();
        deps.InjectDependencies(log);
        ((IPostInjectInit) log).PostInject();

        Assert.DoesNotThrow(() => Parallel.For(0, count, i => log.LogException((i % 3) switch
        {
            0 => new ArgumentException("test"),
            1 => new FormatException("test"),
            _ => new InvalidOperationException("test"),
        })));

        Assert.Multiple(() =>
        {
            Assert.That(log.ExceptionCount, Is.EqualTo(count));
            Assert.That(log.Display().Split("Message: "), Has.Length.EqualTo(RuntimeLog.MaxKept + 1));
        });
    }

    private static ServerNetManagerHarness Start(bool enforce, Action handler)
    {
        var harness = new ServerNetManagerHarness(
            (CVars.NetClientBudgetEnforce.Name, enforce),
            (CVars.NetClientErrorLimit.Name, Limit));
        harness.Server.RegisterNetMessage<ErrorTestMessage>(_ =>
        {
            handler();
            throw new InvalidOperationException("test");
        });
        harness.ConnectAndLogin();
        return harness;
    }

    private sealed class ErrorTestMessage : NetMessage
    {
        public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer)
        {
        }

        public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer)
        {
        }
    }

    private sealed class UncreatableMessage : NetMessage
    {
        public static bool Throw;

        public UncreatableMessage()
        {
            if (Throw)
                throw new InvalidOperationException("test");
        }

        public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer)
        {
        }

        public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer)
        {
        }
    }
}
