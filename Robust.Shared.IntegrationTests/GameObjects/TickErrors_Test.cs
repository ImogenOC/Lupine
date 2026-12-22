using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;
using Serilog.Events;

namespace Robust.UnitTesting.Shared.GameObjects;

/// <summary>
/// Lupine: a queued event or deletion that throws doesn't take the rest of the tick along.
/// </summary>
[TestFixture, TestOf(typeof(EntityManager))]
internal sealed class TickErrors_Test : RobustIntegrationTest
{
    [Test]
    public async Task QueuedEventThatThrowsDoesNotStopTheRest()
    {
        var server = await Setup();
        await server.WaitAssertion(() =>
        {
            var received = server.System<TickErrorTestSystem>().Received;
            var deleted = server.EntMan.Spawn();
            for (var i = 0; i < 4; i++)
            {
                server.EntMan.EventBus.QueueEvent(EventSource.Local, new TickErrorTestEvent(i, i == 1));
            }

            server.EntMan.QueueDeleteEntity(deleted);
            Assert.DoesNotThrow(() => server.EntMan.TickUpdate(0.05f, noPredictions: false, histogram: null));

            Assert.That(received, Is.EqualTo(new[] { 0, 2, 3 }));
            Assert.That(server.EntMan.EntityExists(deleted), Is.False);
        });
    }

    [Test]
    public async Task DeletionThatThrowsDoesNotStopTheRest()
    {
        var server = await Setup();
        await server.WaitAssertion(() =>
        {
            var entMan = (EntityManager) server.EntMan;
            var uids = new EntityUid[4];
            for (var i = 0; i < uids.Length; i++)
            {
                uids[i] = entMan.Spawn();
            }

            entMan.AddComponent<TickErrorTestComponent>(uids[1]).Throw = true;
            foreach (var uid in uids)
            {
                entMan.QueueDeleteEntity(uid);
            }

            Assert.DoesNotThrow(() => entMan.TickUpdate(0.05f, noPredictions: false, histogram: null));

            Assert.That(entMan.EntityExists(uids[0]), Is.False);
            Assert.That(entMan.EntityExists(uids[2]), Is.False);
            Assert.That(entMan.EntityExists(uids[3]), Is.False);

            // Release builds get past this one and delete the entity.
            if (!entMan.TryGetComponent(uids[1], out MetaDataComponent? meta))
                return;

            // Finish the one that threw, or shutting the server down fails.
            entMan.GetComponent<TickErrorTestComponent>(uids[1]).Throw = false;
            entMan.SetLifeStage(meta, EntityLifeStage.MapInitialized);
            entMan.DeleteEntity(uids[1]);
        });
    }

    /// <summary>
    /// An event that queues itself again before it throws is left for the next tick at some point.
    /// </summary>
    [Test]
    public async Task EventThatQueuesItselfAgainEndsTheTick()
    {
        var server = await Setup();
        await server.WaitAssertion(() =>
        {
            var system = server.System<TickErrorTestSystem>();
            system.Requeue = true;
            system.ThrowsLeft = 1000;
            server.EntMan.EventBus.QueueEvent(EventSource.Local, new TickErrorTestEvent(0, true));
            server.EntMan.TickUpdate(0.05f, noPredictions: false, histogram: null);

            Assert.That(system.ThrowsLeft, Is.InRange(900, 999));
            system.Requeue = false;
        });
    }

    /// <summary>
    /// A broken handler for an event that many entities queue is logged once.
    /// </summary>
    [Test]
    public async Task RepeatedEventExceptionIsLoggedOnce()
    {
        var server = await Setup();
        await server.WaitAssertion(() =>
        {
            var log = new LogCatcher();
            var root = server.ResolveDependency<ILogManager>().RootSawmill;
            root.AddHandler(log);

            for (var tick = 0; tick < 3; tick++)
            {
                for (var i = 0; i < 5; i++)
                {
                    server.EntMan.EventBus.QueueEvent(EventSource.Local, new TickErrorTestEvent(i, true));
                }

                server.EntMan.TickUpdate(0.05f, noPredictions: false, histogram: null);
            }

            root.RemoveHandler(log);
            var errors = log.CaughtLogs.Where(l => l.Level >= LogEventLevel.Error).Select(l => l.RenderMessage()).ToArray();
            Assert.That(errors, Has.Length.EqualTo(1));
            Assert.That(errors[0], Does.Contain(nameof(TickErrorTestEvent)));
        });
    }

    private async Task<ServerIntegrationInstance> Setup()
    {
        // The errors are logged on purpose.
        var server = StartServer(new ServerIntegrationOptions { Pool = false, FailureLogLevel = LogLevel.Fatal });
        await server.WaitIdleAsync();
        return server;
    }
}

internal sealed class TickErrorTestEvent(int index, bool shouldThrow) : EntityEventArgs
{
    public readonly int Index = index;
    public readonly bool Throw = shouldThrow;
}

[RegisterComponent]
internal sealed partial class TickErrorTestComponent : Component
{
    public bool Throw;
}

internal sealed partial class TickErrorTestSystem : EntitySystem
{
    public readonly List<int> Received = new();
    public bool Requeue;
    public int ThrowsLeft;

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<TickErrorTestEvent>(OnEvent);
        SubscribeLocalEvent<TickErrorTestComponent, EntityTerminatingEvent>(OnTerminating);
    }

    private void OnEvent(TickErrorTestEvent ev)
    {
        if (ev.Throw)
        {
            // Bounded, so that the test ends without the fix as well.
            if (Requeue && --ThrowsLeft > 0)
                EntityManager.EventBus.QueueEvent(EventSource.Local, ev);

            throw new InvalidOperationException("Test exception in a queued event");
        }

        Received.Add(ev.Index);
    }

    private void OnTerminating(Entity<TickErrorTestComponent> ent, ref EntityTerminatingEvent args)
    {
        if (ent.Comp.Throw)
            throw new InvalidOperationException("Test exception in a deletion");
    }
}
