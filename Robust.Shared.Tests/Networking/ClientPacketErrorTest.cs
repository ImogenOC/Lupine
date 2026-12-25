using System.Collections.Concurrent;
using Lidgren.Network;
using Moq;
using NUnit.Framework;
using Robust.Shared.Configuration;
using Robust.Shared.IoC;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Network.Transfer;
using Robust.Shared.Profiling;
using Robust.Shared.Serialization;
using Robust.Shared.Timing;

namespace Robust.Shared.Tests.Networking;

/// <summary>
/// Lupine: a client reads everything that has arrived before it handles any of it, so a packet that throws must not take
/// the ones after it along.
/// </summary>
[TestFixture, NonParallelizable]
internal sealed class ClientPacketErrorTest
{
    private const NetMessageAccept ToClient = NetMessageAccept.Client | NetMessageAccept.Handshake;

    [Test]
    public void OtherPacketsOfTheBatchAreHandled()
    {
        using var server = new ServerNetManagerHarness();
        server.Server.RegisterNetMessage<ThrowingMessage>(null, ToClient);
        server.Server.RegisterNetMessage<CountedMessage>(null, ToClient);
        server.Server.StartServer();

        // Connecting awaits several things, and everything has to go on on this thread.
        var oldContext = SynchronizationContext.Current;
        var context = new QueueContext();
        SynchronizationContext.SetSynchronizationContext(context);
        var errors = 0;
        var handled = 0;
        var client = NewClient(() => errors++);
        try
        {
            client.RegisterNetMessage<ThrowingMessage>(_ => { }, ToClient);
            client.RegisterNetMessage<CountedMessage>(_ => handled++, ToClient);
            client.ClientConnect("127.0.0.1", server.Port, "tester");
            server.PumpUntil(() =>
                {
                    client.ProcessPackets();
                    context.Run();
                    return server.Connected.Count == 1
                           && client.ClientConnectState == ClientConnectionState.Connected;
                },
                "the client never connected");

            var channel = server.Connected[0];
            server.Server.ServerSendMessage(new ThrowingMessage(), channel);
            for (var i = 0; i < 3; i++)
            {
                server.Server.ServerSendMessage(new CountedMessage(), channel);
            }

            Thread.Sleep(200); // So that they are read together.
            ThrowingMessage.Throw = true;
            server.PumpUntil(() =>
                {
                    client.ProcessPackets();
                    return handled == 3;
                },
                "packets after the one that threw were lost");

            Assert.That(errors, Is.EqualTo(1));
        }
        finally
        {
            ThrowingMessage.Throw = false;
            client.Shutdown("done");
            SynchronizationContext.SetSynchronizationContext(oldContext);
        }
    }

    private static NetManager NewClient(Action onError)
    {
        var sawmill = new Mock<ISawmill>();
        sawmill.Setup(s => s.Error(It.IsAny<string>())).Callback(onError);
        var logManager = new Mock<ILogManager>();
        logManager.Setup(l => l.GetSawmill(It.IsAny<string>())).Returns(sawmill.Object);
        logManager.SetupGet(l => l.RootSawmill).Returns(sawmill.Object);

        var config = new ConfigurationManager();
        var deps = new DependencyCollection();
        deps.RegisterInstance<ILogManager>(logManager.Object);
        deps.RegisterInstance<IGameTiming>(new GameTiming());
        deps.RegisterInstance<IConfigurationManagerInternal>(config);
        deps.RegisterInstance<IConfigurationManager>(config);
        deps.RegisterInstance<IRobustSerializer>(new Mock<IRobustSerializer>().Object);
        deps.RegisterInstance<ITransferManager>(new Mock<ITransferManager>().Object);
        deps.RegisterInstance<IAuthManager>(new Mock<IAuthManager>().Object);
        deps.RegisterInstance<IHWId>(new Mock<IHWId>().Object);
        deps.RegisterInstance<ProfManager>(new ProfManager());
        deps.RegisterInstance<HttpClientHolder>(new HttpClientHolder());
        deps.BuildGraph();
        deps.InjectDependencies(config);
        config.Initialize(false);
        config.LoadCVarsFromType(typeof(CVars));

        var client = new NetManager();
        deps.InjectDependencies(client);
        ((IPostInjectInit) client).PostInject();
        client.Initialize(false);
        return client;
    }

    private sealed class QueueContext : SynchronizationContext
    {
        private readonly ConcurrentQueue<(SendOrPostCallback, object?)> _queue = new();

        public override void Post(SendOrPostCallback d, object? state)
        {
            _queue.Enqueue((d, state));
        }

        public void Run()
        {
            while (_queue.TryDequeue(out var item))
            {
                item.Item1(item.Item2);
            }
        }
    }

    private class CountedMessage : NetMessage
    {
        public override void ReadFromBuffer(NetIncomingMessage buffer, IRobustSerializer serializer)
        {
        }

        public override void WriteToBuffer(NetOutgoingMessage buffer, IRobustSerializer serializer)
        {
        }

        public override NetDeliveryMethod DeliveryMethod => NetDeliveryMethod.ReliableOrdered;
    }

    private sealed class ThrowingMessage : CountedMessage
    {
        public static bool Throw;

        public ThrowingMessage()
        {
            if (Throw)
                throw new InvalidOperationException("test");
        }
    }
}
