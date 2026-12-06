using System;
using System.Diagnostics;
using System.Threading;
using NUnit.Framework;
using Robust.Shared.Threading;

namespace Robust.Shared.IntegrationTests.Threading;

/// <summary>
/// Lupine: a blocking parallel job's caller claims batches too. Its batches used to queue behind whatever already
/// filled the thread pool, such as the async PVS send of the last tick, while the game thread slept.
/// </summary>
[TestFixture, NonParallelizable, TestOf(typeof(ParallelManager))]
internal sealed class ParallelCallerRuns_Test
{
    private sealed class CountingJob(int amount, int batchSize) : IParallelRobustJob
    {
        public readonly int[] Runs = new int[amount];
        public readonly int[] Threads = new int[amount];
        public int BatchSize => batchSize;

        public void Execute(int index)
        {
            Interlocked.Increment(ref Runs[index]);
            Threads[index] = Environment.CurrentManagedThreadId;
        }
    }

    [Test]
    public void EveryIndexRunsOnce([Values(3, 64, 1000, 4097)] int amount, [Values(1, 7, 64)] int batchSize)
    {
        var parallel = new ParallelManager();
        var job = new CountingJob(amount, batchSize);

        parallel.ProcessNow(job, amount);

        Assert.That(job.Runs, Is.All.EqualTo(1));
    }

    [Test]
    public void FinishesWhileThePoolIsBusy()
    {
        var parallel = new ParallelManager();
        // Not disposed: blockers and the watchdog may still be waiting on it when the test returns.
        var release = new ManualResetEventSlim();
        var blockers = Environment.ProcessorCount * 4;
        var started = 0;

        for (var i = 0; i < blockers; i++)
        {
            ThreadPool.UnsafeQueueUserWorkItem(_ =>
            {
                Interlocked.Increment(ref started);
                release.Wait(TimeSpan.FromSeconds(30));
            }, null);
        }

        // A plain thread lets the pool go if the job never finishes, so a failure doesn't hang the run.
        var watchdog = new Thread(() =>
        {
            Thread.Sleep(TimeSpan.FromSeconds(10));
            release.Set();
        }) { IsBackground = true };
        watchdog.Start();

        try
        {
            SpinWait.SpinUntil(() => Volatile.Read(ref started) >= Environment.ProcessorCount, TimeSpan.FromSeconds(5));

            const int amount = 256;
            var job = new CountingJob(amount, 4);
            var caller = Environment.CurrentManagedThreadId;
            var watch = Stopwatch.StartNew();
            parallel.ProcessNow(job, amount);
            watch.Stop();

            Assert.Multiple(() =>
            {
                Assert.That(job.Runs, Is.All.EqualTo(1));
                Assert.That(watch.Elapsed, Is.LessThan(TimeSpan.FromSeconds(2)),
                    "the caller waited for a busy pool instead of running its batches");
                Assert.That(job.Threads, Has.Some.EqualTo(caller), "the caller ran none of its batches");
            });
        }
        finally
        {
            release.Set();
        }
    }
}
