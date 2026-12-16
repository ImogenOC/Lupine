using System;
using Prometheus;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Map.Components;
using Robust.Shared.Physics;
using Robust.Shared.Physics.BroadPhase;
using Robust.Shared.Timing;

namespace Robust.Server.Physics;

/// <summary>
/// Lupine: samples the quality of every broadphase tree every <see cref="CVars.PhysicsTreeMetricsInterval"/> seconds.
/// Moved proxies are reinserted without rotations and nothing rebuilds the trees during a round, so they can degrade
/// as things move; a worse tree makes every pair search, lookup and grid query slower. Area ratio is the summed
/// perimeter of internal nodes over the root's (lower is tighter); height is the longest root-to-leaf path.
/// </summary>
internal sealed class BroadphaseTreeMetricsSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameTiming _timing = default!;

    private static readonly string[] LabelNames = { "scope", "tree" };

    private static readonly Gauge Nodes = Metrics.CreateGauge(
        "robust_physics_tree_nodes",
        "Nodes in broadphase trees, summed by scope (map or grid) and tree",
        new GaugeConfiguration { LabelNames = LabelNames });

    private static readonly Gauge AreaRatio = Metrics.CreateGauge(
        "robust_physics_tree_area_ratio",
        "Node-weighted mean area ratio of broadphase trees (lower is tighter)",
        new GaugeConfiguration { LabelNames = LabelNames });

    private static readonly Gauge AreaRatioMax = Metrics.CreateGauge(
        "robust_physics_tree_area_ratio_max",
        "Worst area ratio among broadphase trees with at least 64 nodes",
        new GaugeConfiguration { LabelNames = LabelNames });

    private static readonly Gauge HeightMax = Metrics.CreateGauge(
        "robust_physics_tree_height_max",
        "Tallest broadphase tree",
        new GaugeConfiguration { LabelNames = LabelNames });

    private static readonly Gauge SampleSeconds = Metrics.CreateGauge(
        "robust_physics_tree_sample_seconds",
        "Main-thread time the last tree sample took");

    private static readonly string[] TreeNames = { "dynamic", "static", "sundries", "static_sundries" };

    private TimeSpan _interval;
    private TimeSpan _next;

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_cfg, CVars.PhysicsTreeMetricsInterval, v => _interval = TimeSpan.FromSeconds(v), true);
    }

    public override void Update(float frameTime)
    {
        if (_interval <= TimeSpan.Zero || _timing.RealTime < _next)
            return;

        _next = _timing.RealTime + _interval;
        Sample();
    }

    /// <summary>Samples every tree now. Returns the nodes counted, for tests.</summary>
    internal long Sample()
    {
        var start = System.Diagnostics.Stopwatch.GetTimestamp();

        // [scope, tree]: nodes, area-ratio x nodes, worst ratio, tallest.
        var nodes = new long[2, 4];
        var weighted = new double[2, 4];
        var worst = new double[2, 4];
        var tallest = new int[2, 4];

        var query = AllEntityQuery<BroadphaseComponent>();
        while (query.MoveNext(out var uid, out var broadphase))
        {
            var scope = HasComp<MapComponent>(uid) ? 0 : 1;
            Add(scope, 0, (broadphase.DynamicTree as DynamicTreeBroadPhase)?.Tree);
            Add(scope, 1, (broadphase.StaticTree as DynamicTreeBroadPhase)?.Tree);
            Add(scope, 2, broadphase.SundriesTree?._b2Tree);
            Add(scope, 3, broadphase.StaticSundriesTree?._b2Tree);
        }

        for (var s = 0; s < 2; s++)
        {
            var scopeName = s == 0 ? "map" : "grid";
            for (var t = 0; t < 4; t++)
            {
                Nodes.WithLabels(scopeName, TreeNames[t]).Set(nodes[s, t]);
                AreaRatio.WithLabels(scopeName, TreeNames[t]).Set(nodes[s, t] == 0 ? 0 : weighted[s, t] / nodes[s, t]);
                AreaRatioMax.WithLabels(scopeName, TreeNames[t]).Set(worst[s, t]);
                HeightMax.WithLabels(scopeName, TreeNames[t]).Set(tallest[s, t]);
            }
        }

        SampleSeconds.Set(System.Diagnostics.Stopwatch.GetElapsedTime(start).TotalSeconds);

        long total = 0;
        foreach (var n in nodes)
        {
            total += n;
        }

        return total;

        void Add<T>(int scope, int tree, B2DynamicTree<T>? b2)
        {
            if (b2 == null)
                return;

            var count = b2.NodeCount;
            if (count <= 1)
                return;

            var ratio = b2.AreaRatio;
            nodes[scope, tree] += count;
            weighted[scope, tree] += ratio * count;
            tallest[scope, tree] = Math.Max(tallest[scope, tree], b2.Height);
            if (count >= 64)
                worst[scope, tree] = Math.Max(worst[scope, tree], ratio);
        }
    }
}
