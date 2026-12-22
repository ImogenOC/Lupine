using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;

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

    public override void Initialize()
    {
        base.Initialize();
        SubscribeLocalEvent<TickErrorTestEvent>(OnEvent);
        SubscribeLocalEvent<TickErrorTestComponent, EntityTerminatingEvent>(OnTerminating);
    }

    private void OnEvent(TickErrorTestEvent ev)
    {
        if (ev.Throw)
            throw new InvalidOperationException("Test exception in a queued event");

        Received.Add(ev.Index);
    }

    private void OnTerminating(Entity<TickErrorTestComponent> ent, ref EntityTerminatingEvent args)
    {
        if (ent.Comp.Throw)
            throw new InvalidOperationException("Test exception in a deletion");
    }
}
