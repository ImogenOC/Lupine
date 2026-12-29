using Moq;
using NUnit.Framework;
using Robust.Shared.Asynchronous;
using Robust.Shared.Exceptions;

namespace Robust.Shared.Tests.Asynchronous;

/// <summary>
/// Lupine: a callback that holds up the main thread is named, by its method or by the async method it continues.
/// </summary>
[TestFixture]
[TestOf(typeof(RobustSynchronizationContext))]
internal sealed class SlowCallbackTest
{
    private static readonly TimeSpan Threshold = TimeSpan.FromMilliseconds(100);

    private readonly List<string> _reports = new();
    private RobustSynchronizationContext _context = default!;

    [SetUp]
    public void Setup()
    {
        _reports.Clear();
        _context = new RobustSynchronizationContext(new Mock<IRuntimeLog>().Object);
        _context.WatchSlowCallbacks(Threshold, (name, elapsed, _) =>
        {
            Assert.That(elapsed, Is.GreaterThanOrEqualTo(Threshold));
            _reports.Add(name);
        });
    }

    [Test]
    public void SlowCallbackIsNamed()
    {
        _context.Post(static _ => SleepLong(), null);
        _context.ProcessPendingTasks();

        Assert.That(_reports, Has.Count.EqualTo(1));
        Assert.That(_reports[0], Does.Contain(nameof(SlowCallbackTest)));
    }

    [Test]
    public void StateThatIsTheCallbackIsNamed()
    {
        _context.Post(static state => ((Action) state!).Invoke(), (Action) SleepLong);
        _context.ProcessPendingTasks();

        Assert.That(_reports, Has.Count.EqualTo(1));
        Assert.That(_reports[0], Does.Contain(nameof(SleepLong)));
    }

    [Test]
    public void AsyncMethodIsNamed()
    {
        var source = new TaskCompletionSource();
        var previous = SynchronizationContext.Current;
        Task task;
        try
        {
            SynchronizationContext.SetSynchronizationContext(_context);
            task = SleepAfter(source.Task);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(previous);
        }

        source.SetResult();
        Assert.That(task.IsCompleted, Is.False, "the rest has to wait for the context");
        _context.ProcessPendingTasks();
        Assert.That(task.IsCompletedSuccessfully);

        Assert.That(_reports, Has.Count.EqualTo(1));
        Assert.That(_reports[0], Does.Contain(nameof(SleepAfter)));
    }

    [Test]
    public void OffMeansOff()
    {
        _context.WatchSlowCallbacks(TimeSpan.Zero, (name, _, _) => _reports.Add(name));
        _context.Post(static _ => SleepLong(), null);
        _context.ProcessPendingTasks();
        Assert.That(_reports, Is.Empty);
    }

    private static async Task SleepAfter(Task task)
    {
        await task;
        SleepLong();
    }

    private static void SleepLong()
    {
        Thread.Sleep(150);
    }
}
