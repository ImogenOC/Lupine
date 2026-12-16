using Prometheus;
using Robust.Shared.Timing;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Robust.Server.GameStates;

// Lupine: per-session PVS costs, timed on whichever thread does the work. robust_game_state_update_usage times the ack,
// leave and send jobs only with net.pvs_async off, and times session builds as wall time across workers; these
// counters add up CPU time per phase, so a rate divided by the player count is the cost per player. Entity counts by
// kind give the slope of each phase against what it walks, and the ack lag shows how stale each client's acks are.
internal sealed partial class PvsSystem
{
    private static readonly Counter SessionSeconds = Metrics.CreateCounter(
        "robust_pvs_session_seconds_total",
        "CPU time spent on PVS work for single sessions, by phase",
        new CounterConfiguration { LabelNames = new[] { "phase" } });

    private static readonly Counter SessionEntities = Metrics.CreateCounter(
        "robust_pvs_session_entities_total",
        "Entities handled for single sessions, summed over sessions and ticks, by kind",
        new CounterConfiguration { LabelNames = new[] { "kind" } });

    private static readonly Histogram AckLag = Metrics.CreateHistogram(
        "robust_pvs_ack_lag_ticks",
        "Ticks between the state being built and the last state its client acked, per session per tick",
        new HistogramConfiguration { Buckets = Histogram.LinearBuckets(1, 1, 30) });

    private static readonly Counter AckMissed = Metrics.CreateCounter(
        "robust_pvs_ack_missed_total",
        "Acks of a tick no longer in the sent history, which leave the entities sent since unacked");

    private static readonly Counter FullStates = Metrics.CreateCounter(
        "robust_pvs_full_states_total",
        "Game states built from tick zero (joins and full-state requests)");

    private static readonly Counter.Child BuildSeconds = SessionSeconds.WithLabels("build");
    private static readonly Counter.Child SerializeSeconds = SessionSeconds.WithLabels("serialize");
    private static readonly Counter.Child AckSeconds = SessionSeconds.WithLabels("ack");
    private static readonly Counter.Child LeaveSeconds = SessionSeconds.WithLabels("leave");
    private static readonly Counter.Child SendSeconds = SessionSeconds.WithLabels("send");

    private static readonly Counter.Child InViewEntities = SessionEntities.WithLabels("in_view");
    private static readonly Counter.Child StateEntities = SessionEntities.WithLabels("states");
    private static readonly Counter.Child EnteringEntities = SessionEntities.WithLabels("entering");
    private static readonly Counter.Child NewEntities = SessionEntities.WithLabels("new");
    private static readonly Counter.Child DeletionEntities = SessionEntities.WithLabels("deletions");
    private static readonly Counter.Child AckedEntities = SessionEntities.WithLabels("acked");
    private static readonly Counter.Child LeaveWalkedEntities = SessionEntities.WithLabels("leave_walked");

    private bool _sessionMetrics;

    private void OnSessionMetricsChanged(bool value) => _sessionMetrics = value;

    /// <summary>A start timestamp for <see cref="StopTimer"/>, or 0 while session metrics are off.</summary>
    private long StartTimer() => _sessionMetrics ? Stopwatch.GetTimestamp() : 0;

    private static void StopTimer(Counter.Child counter, long start)
    {
        if (start != 0)
            counter.Inc(Stopwatch.GetElapsedTime(start).TotalSeconds);
    }

    private void CountEntities(Counter.Child counter, int count)
    {
        if (_sessionMetrics && count > 0)
            counter.Inc(count);
    }

    /// <summary>What a built state holds. Runs on the session's thread before its lists are cleared.</summary>
    private void RecordBuiltState(PvsSession session)
    {
        if (!_sessionMetrics)
            return;

        StateEntities.Inc(session.States.Count);
        DeletionEntities.Inc(session.Deletions.Count);
        EnteringEntities.Inc(session.Budget.EnterCount);
        NewEntities.Inc(session.Budget.NewCount);

        if (session.FromTick == GameTick.Zero)
            FullStates.Inc();
        else
            AckLag.Observe(_gameTiming.CurTick.Value - session.FromTick.Value);
    }

    private void CountMissedAck()
    {
        if (_sessionMetrics)
            AckMissed.Inc();
    }

    /// <summary>For tests: CPU seconds recorded for a phase so far.</summary>
    internal static double SessionSecondsRecorded(string phase) => SessionSeconds.WithLabels(phase).Value;

    /// <summary>For tests: entities counted for a kind so far.</summary>
    internal static double SessionEntitiesCounted(string kind) => SessionEntities.WithLabels(kind).Value;

    /// <summary>For tests: ack lag samples recorded so far.</summary>
    internal static long AckLagSamples => AckLag.Count;
}
