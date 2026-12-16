using System.Collections.Generic;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Reflection;
using Robust.UnitTesting.Server;

namespace Robust.UnitTesting.Shared.GameObjects;

/// <summary>
/// Lupine: pin down ordered dispatch across broadcast and directed handlers, nested raises from inside a handler,
/// the single-handler path, and a component removed by an earlier handler. Written for Lupine's pooled buffer
/// (v297); kept for upstream's archetype dispatch (v298).
/// </summary>
internal sealed partial class EntityEventBusTests
{
    private static (IEntityManager EntMan, EntityUid Outer, EntityUid Inner) OrderedBufferSetup()
    {
        var sim = RobustServerSimulation
            .NewSimulation()
            .RegisterComponents(f =>
            {
                f.RegisterClass<OrderAComponent>();
                f.RegisterClass<OrderBComponent>();
                f.RegisterClass<OrderCComponent>();
            })
            .RegisterEntitySystems(f =>
            {
                f.LoadExtraSystemType<OrderedBufferASystem>();
                f.LoadExtraSystemType<OrderedBufferBroadcastSystem>();
                f.LoadExtraSystemType<OrderedBufferBSystem>();
                f.LoadExtraSystemType<OrderedBufferCSystem>();
            })
            .InitializeInstance();

        var entMan = sim.Resolve<IEntityManager>();

        var outer = entMan.Spawn();
        entMan.AddComponent<OrderAComponent>(outer);
        entMan.AddComponent<OrderBComponent>(outer);
        entMan.AddComponent<OrderCComponent>(outer);

        var inner = entMan.Spawn();
        entMan.AddComponent<OrderAComponent>(inner);
        entMan.AddComponent<OrderCComponent>(inner);

        return (entMan, outer, inner);
    }

    [Test]
    public void OrderedDispatchMixesBroadcastAndDirected()
    {
        var (entMan, outer, _) = OrderedBufferSetup();

        var ev = new OrderedBufferEvent();
        entMan.EventBus.RaiseLocalEvent(outer, ev, true);

        Assert.That(ev.Log, Is.EqualTo(new[]
        {
            ("A", outer, 0),
            ("Broadcast", EntityUid.Invalid, 0),
            ("B", outer, 0),
            ("C", outer, 0),
        }));
    }

    [Test]
    public void OrderedDispatchNestedRaisesKeepTheirOwnHandlers()
    {
        var (entMan, outer, inner) = OrderedBufferSetup();

        // A on the outer entity raises the same event on the inner entity, whose A raises it on the outer entity
        // again. Each raise must finish its own handlers, for its own entity, after the nested one returns.
        var ev = new OrderedBufferEvent();
        ev.Nest.Enqueue(inner);
        ev.Nest.Enqueue(outer);
        entMan.EventBus.RaiseLocalEvent(outer, ev, true);

        Assert.That(ev.Log, Is.EqualTo(new[]
        {
            ("A", outer, 0),
            ("A", inner, 1),
            ("A", outer, 2),
            ("Broadcast", EntityUid.Invalid, 2),
            ("B", outer, 2),
            ("C", outer, 2),
            ("Broadcast", EntityUid.Invalid, 1),
            ("C", inner, 1),
            ("Broadcast", EntityUid.Invalid, 0),
            ("B", outer, 0),
            ("C", outer, 0),
        }));
    }

    [Test]
    public void OrderedDispatchSingleHandler()
    {
        var (entMan, outer, inner) = OrderedBufferSetup();
        entMan.RemoveComponent<OrderAComponent>(outer);
        entMan.RemoveComponent<OrderCComponent>(outer);
        var bare = entMan.Spawn();

        // One directed handler and no broadcast.
        var directed = new OrderedBufferEvent();
        entMan.EventBus.RaiseLocalEvent(outer, directed);
        Assert.That(directed.Log, Is.EqualTo(new[] { ("B", outer, 0) }));

        // One broadcast handler and no directed ones.
        var broadcast = new OrderedBufferEvent();
        entMan.EventBus.RaiseLocalEvent(bare, broadcast, true);
        Assert.That(broadcast.Log, Is.EqualTo(new[] { ("Broadcast", EntityUid.Invalid, 0) }));

        // No handlers at all.
        var none = new OrderedBufferEvent();
        entMan.EventBus.RaiseLocalEvent(bare, none);
        Assert.That(none.Log, Is.Empty);

        // Two directed handlers, no broadcast.
        var two = new OrderedBufferEvent();
        entMan.EventBus.RaiseLocalEvent(inner, two);
        Assert.That(two.Log, Is.EqualTo(new[] { ("A", inner, 0), ("C", inner, 0) }));
    }

    [Test]
    public void OrderedDispatchSkipsComponentRemovedByEarlierHandler()
    {
        var (entMan, outer, _) = OrderedBufferSetup();

        var ev = new OrderedBufferEvent { RemoveC = true };
        entMan.EventBus.RaiseLocalEvent(outer, ev, true);

        Assert.That(ev.Log, Is.EqualTo(new[]
        {
            ("A", outer, 0),
            ("Broadcast", EntityUid.Invalid, 0),
            ("B", outer, 0),
        }));
        Assert.That(entMan.HasComponent<OrderCComponent>(outer), Is.False);
    }

    private sealed class OrderedBufferEvent
    {
        public readonly List<(string Handler, EntityUid Uid, int Depth)> Log = new();
        public readonly Queue<EntityUid> Nest = new();
        public int Depth;
        public bool RemoveC;
    }

    [Reflect(false)]
    private sealed class OrderedBufferASystem : EntitySystem
    {
        public override void Initialize()
        {
            SubscribeLocalEvent<OrderAComponent, OrderedBufferEvent>(OnEvent,
                before: new[] { typeof(OrderedBufferBroadcastSystem) });
        }

        private void OnEvent(EntityUid uid, OrderAComponent comp, OrderedBufferEvent ev)
        {
            ev.Log.Add(("A", uid, ev.Depth));

            if (ev.RemoveC)
                RemComp<OrderCComponent>(uid);

            if (!ev.Nest.TryDequeue(out var target))
                return;

            var depth = ev.Depth;
            ev.Depth = depth + 1;
            RaiseLocalEvent(target, ev, true);
            ev.Depth = depth;
        }
    }

    [Reflect(false)]
    private sealed class OrderedBufferBroadcastSystem : EntitySystem
    {
        public override void Initialize()
        {
            SubscribeLocalEvent<OrderedBufferEvent>(ev => ev.Log.Add(("Broadcast", EntityUid.Invalid, ev.Depth)));
        }
    }

    [Reflect(false)]
    private sealed class OrderedBufferBSystem : EntitySystem
    {
        public override void Initialize()
        {
            SubscribeLocalEvent<OrderBComponent, OrderedBufferEvent>(
                (uid, _, ev) => ev.Log.Add(("B", uid, ev.Depth)),
                after: new[] { typeof(OrderedBufferBroadcastSystem) });
        }
    }

    [Reflect(false)]
    private sealed class OrderedBufferCSystem : EntitySystem
    {
        public override void Initialize()
        {
            SubscribeLocalEvent<OrderCComponent, OrderedBufferEvent>(
                (uid, _, ev) => ev.Log.Add(("C", uid, ev.Depth)),
                after: new[] { typeof(OrderedBufferBSystem) });
        }
    }
}
