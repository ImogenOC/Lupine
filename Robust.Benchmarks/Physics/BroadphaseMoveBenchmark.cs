using System;
using System.Numerics;
using BenchmarkDotNet.Attributes;
using Robust.Shared.Analyzers;
using Robust.Shared.Maths;
using Robust.Shared.Physics;

namespace Robust.Benchmarks.Physics;

/// <summary>
/// Bodies that walk around in a broadphase tree, and what lookups in that tree cost after they did so for a while.
/// </summary>
[Virtual]
public class BroadphaseMoveBenchmark
{
    private const int Queries = 256;

    private B2DynamicTree<int> _tree = default!;
    private DynamicTree.Proxy[] _movers = default!;
    private Vector2[] _positions = default!;
    private Vector2[] _velocities = default!;
    private readonly Vector2[] _points = new Vector2[Queries];
    private Random _random = default!;
    private float _size;

    /// <summary>
    /// How far a body may move before it gets a new place in the tree, where 0 is physics.tree_refit off. 1000 is no limit.
    /// </summary>
    [Params(0f, 0.4f, 0.6f, 0.8f, 1000f)]
    public float Refit;

    /// <summary>Boxes that stay where they are, on 1 in 4 tiles. With 100, two in three bodies move.</summary>
    [Params(100, 500, 10_000)]
    public int Still;

    [Params(200)]
    public int Moving;

    /// <summary>Metres per tick: someone who walks, something quicker, and a round.</summary>
    [Params(0.15f, 0.3f, 1.2f)]
    public float Speed;

    [GlobalSetup]
    public void GlobalSetup()
    {
        _random = new Random(1229);
        _tree = new B2DynamicTree<int> { RefitMoves = Refit > 0, RefitDistance = Refit };
        _size = MathF.Sqrt(Still * 4);
        for (var i = 0; i < Still; i++)
        {
            _tree.CreateProxy(Box(RandomPoint()), uint.MaxValue, i);
        }

        _movers = new DynamicTree.Proxy[Moving];
        _positions = new Vector2[Moving];
        _velocities = new Vector2[Moving];
        for (var i = 0; i < Moving; i++)
        {
            _positions[i] = RandomPoint();
            _velocities[i] = new Angle(_random.NextDouble() * Math.Tau).ToVec() * Speed;
            _movers[i] = _tree.CreateProxy(Box(_positions[i]), uint.MaxValue, Still + i);
        }

        for (var i = 0; i < Queries; i++)
        {
            _points[i] = RandomPoint();
        }

        // A few minutes, so that the lookups see what is left of the tree.
        for (var i = 0; i < 5000; i++)
        {
            Move();
        }

        Console.WriteLine($"Area ratio {_tree.AreaRatio}, height {_tree.Height}");
    }

    /// <summary>One tick of everything that moves.</summary>
    [Benchmark]
    public void Move()
    {
        for (var i = 0; i < _movers.Length; i++)
        {
            ref var position = ref _positions[i];
            ref var velocity = ref _velocities[i];
            position += velocity;
            if (position.X < 0 || position.X > _size)
                velocity.X = -velocity.X;
            if (position.Y < 0 || position.Y > _size)
                velocity.Y = -velocity.Y;

            _tree.MoveProxy(_movers[i], Box(position));
        }
    }

    [Benchmark(OperationsPerInvoke = Queries)]
    public int Query()
    {
        var count = 0;
        foreach (var point in _points)
        {
            _tree.Query(ref count, static (ref int found, DynamicTree.Proxy _) =>
            {
                found++;
                return true;
            }, Box2.CenteredAround(point, new Vector2(3, 3)));
        }

        return count;
    }

    private Vector2 RandomPoint() => new Vector2(_random.NextSingle(), _random.NextSingle()) * _size;

    private static Box2 Box(Vector2 position) => Box2.CenteredAround(position, new Vector2(0.7f, 0.7f));
}
