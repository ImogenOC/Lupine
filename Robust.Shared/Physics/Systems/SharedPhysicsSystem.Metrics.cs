using Prometheus;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Robust.Shared.Physics.Systems;

// Lupine: where a physics step spends its time. PhysicsSystem.Update is the top main-thread system live (about 135 ms/s
// at 160 players), but the profiler groups around its phases only record while prof.enabled is on. These count each
// phase's main-thread time across substeps, plus what the step walks, at two clock reads per phase per substep.
public abstract partial class SharedPhysicsSystem
{
    private static readonly Counter PhaseSeconds = Metrics.CreateCounter(
        "robust_physics_phase_seconds_total",
        "Main-thread time spent in each phase of the physics step, summed over substeps",
        new CounterConfiguration { LabelNames = new[] { "phase" } });

    private static readonly Gauge AwakeBodyGauge = Metrics.CreateGauge(
        "robust_physics_awake_bodies",
        "Bodies in the awake set at the last physics step");

    private static readonly Gauge IslandGauge = Metrics.CreateGauge(
        "robust_physics_islands",
        "Islands built at the last physics step");

    private static readonly Counter StepCounter = Metrics.CreateCounter(
        "robust_physics_steps_total",
        "Physics substeps run");

    private static readonly Counter.Child PreSolveSeconds = PhaseSeconds.WithLabels("pre_solve");
    private static readonly Counter.Child BroadphaseSeconds = PhaseSeconds.WithLabels("broadphase");
    private static readonly Counter.Child CollideSeconds = PhaseSeconds.WithLabels("collide");
    private static readonly Counter.Child BuildIslandsSeconds = PhaseSeconds.WithLabels("build_islands");
    private static readonly Counter.Child SolveIslandsSeconds = PhaseSeconds.WithLabels("solve_islands");
    private static readonly Counter.Child CleanupSeconds = PhaseSeconds.WithLabels("cleanup");
    private static readonly Counter.Child ClearForcesSeconds = PhaseSeconds.WithLabels("clear_forces");
    private static readonly Counter.Child PostSolveSeconds = PhaseSeconds.WithLabels("post_solve");

    private static long PhaseStart() => Stopwatch.GetTimestamp();

    private static void PhaseEnd(Counter.Child counter, long start)
    {
        counter.Inc(Stopwatch.GetElapsedTime(start).TotalSeconds);
    }

    /// <summary>For tests: seconds recorded for a phase so far.</summary>
    internal static double PhaseSecondsRecorded(string phase) => PhaseSeconds.WithLabels(phase).Value;

    /// <summary>For tests: substeps recorded so far.</summary>
    internal static double StepsRecorded => StepCounter.Value;
}
