using System;
using System.Collections.Generic;
using BenchmarkDotNet.Attributes;
using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.UnitTesting.Server;

namespace Robust.Benchmarks.EntityManager;

/// <summary>
/// Lupine: loops over a component 3,000 of 100,000 entities have, together with one or two more, and plain lookups on
/// the same entities. Transform and MetaData are stored densely, B is not.
/// </summary>
[Virtual]
public partial class MultiComponentQueryBenchmark
{
    private const int Entities = 100_000;
    private const int Matches = 3_000;

    private IEntityManager _entMan = default!;
    private EntityUid[] _uids = default!;
    private EntityQuery<TransformComponent> _xformQuery;

    [GlobalSetup]
    public void GlobalSetup()
    {
        var sim = RobustServerSimulation
            .NewSimulation()
            .RegisterComponents(factory =>
            {
                factory.RegisterClass<A>();
                factory.RegisterClass<B>();
            })
            .InitializeInstance();

        _entMan = sim.Resolve<IEntityManager>();

        var uids = new List<EntityUid>(Entities);
        for (var i = 0; i < Entities; i++)
        {
            uids.Add(_entMan.SpawnEntity(null, MapCoordinates.Nullspace));
        }

        // A live server's loops visit entities in no useful order.
        var random = new Random(3);
        for (var i = 0; i < Matches; i++)
        {
            var pick = random.Next(i, Entities);
            (uids[i], uids[pick]) = (uids[pick], uids[i]);
            _entMan.AddComponent<A>(uids[i]);
        }

        for (var i = 0; i < Entities; i += 2)
        {
            _entMan.AddComponent<B>(uids[i]);
        }

        _uids = uids.GetRange(0, Matches).ToArray();
        _xformQuery = _entMan.GetEntityQuery<TransformComponent>();
    }

    [Benchmark(OperationsPerInvoke = Matches)]
    public int Transform()
    {
        var found = 0;
        var query = _entMan.EntityQueryEnumerator<A, TransformComponent>();
        while (query.MoveNext(out _, out var xform))
        {
            found += xform.ChildCount + 1;
        }

        return found;
    }

    [Benchmark(OperationsPerInvoke = Matches)]
    public int AllTransform()
    {
        var found = 0;
        var query = _entMan.AllEntityQueryEnumerator<A, TransformComponent>();
        while (query.MoveNext(out _, out var xform))
        {
            found += xform.ChildCount + 1;
        }

        return found;
    }

    [Benchmark(OperationsPerInvoke = Matches)]
    public int TransformAndMetaData()
    {
        var found = 0;
        var query = _entMan.EntityQueryEnumerator<A, TransformComponent, MetaDataComponent>();
        while (query.MoveNext(out _, out var xform, out _))
        {
            found += xform.ChildCount + 1;
        }

        return found;
    }

    [Benchmark(OperationsPerInvoke = Matches)]
    public int NotDense()
    {
        var found = 0;
        var query = _entMan.EntityQueryEnumerator<A, B>();
        while (query.MoveNext(out _, out var b))
        {
            found += b.Value;
        }

        return found;
    }

    [Benchmark(OperationsPerInvoke = Matches)]
    public int LookupTryComp()
    {
        var found = 0;
        foreach (var uid in _uids)
        {
            if (_xformQuery.TryComp(uid, out var xform))
                found += xform.ChildCount + 1;
        }

        return found;
    }

    [Benchmark(OperationsPerInvoke = Matches)]
    public int LookupComp()
    {
        var found = 0;
        foreach (var uid in _uids)
        {
            found += _xformQuery.Comp(uid).ChildCount + 1;
        }

        return found;
    }

    [ComponentProtoName("MultiQueryA")]
    public sealed partial class A : Component;

    [ComponentProtoName("MultiQueryB")]
    public sealed partial class B : Component
    {
        public int Value = 1;
    }
}
