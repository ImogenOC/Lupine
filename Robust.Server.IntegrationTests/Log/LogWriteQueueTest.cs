using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.Log;
using Robust.Shared.Log;

namespace Robust.UnitTesting.Server.Logging;

/// <summary>
/// Lupine: a thread that logs never waits for the console or the disk, and nothing is lost or reordered without a
/// notice of it.
/// </summary>
[TestFixture]
[TestOf(typeof(LogWriteQueue))]
public sealed class LogWriteQueueTest
{
    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(30);

    [Test]
    public void StuckWriteDoesNotBlockLogging()
    {
        using var queue = new LogWriteQueue();
        using var stream = new GateStream();
        using var log = MakeLog(queue, stream, out _);
        stream.Block();

        var logging = Task.Run(() =>
        {
            for (var i = 0; i < 1000; i++)
            {
                log.RootSawmill.Error($"line {i}");
            }
        });

        Assert.That(logging.Wait(Patience), "Logging waited for the write.");
        Assert.That(stream.Entered.Wait(Patience), "Nothing was written.");
        Assert.That(queue.Length, Is.EqualTo(1000));

        Thread.Sleep(50);
        Assert.That(queue.LongestWrite, Is.GreaterThan(TimeSpan.FromMilliseconds(40)), "A write still running counts.");

        stream.Open();
        Assert.That(queue.Flush());
        Assert.That(queue.Length, Is.Zero);
        Assert.That(stream.Lines, Is.EqualTo(Enumerable.Range(0, 1000).Select(i => $"Error root: line {i}")));
    }

    [Test]
    public void OrderIsKeptWithinAHandler()
    {
        const int threads = 4;
        const int lines = 5000;

        using var queue = new LogWriteQueue();
        using var first = new GateStream();
        using var second = new GateStream();
        using var log = MakeLog(queue, first, out _);
        log.RootSawmill.AddHandler(new TestHandler(queue, second));

        Parallel.For(0, threads, new ParallelOptions { MaxDegreeOfParallelism = threads }, thread =>
        {
            for (var i = 0; i < lines; i++)
            {
                log.RootSawmill.Log(i % 100 == 0 ? LogLevel.Error : LogLevel.Info, $"{thread} {i}");
            }
        });

        Assert.That(queue.Flush());

        foreach (var stream in new[] { first, second })
        {
            var next = new int[threads];
            foreach (var line in stream.Lines)
            {
                var parts = line.Split(' ');
                var thread = int.Parse(parts[2]);
                Assert.That(int.Parse(parts[3]), Is.EqualTo(next[thread]++));
            }

            Assert.That(next, Is.All.EqualTo(lines));
        }
    }

    [Test]
    public void DroppedLinesAreCountedWhereTheyAreMissing()
    {
        using var queue = new LogWriteQueue(capacity: 2000);
        using var stream = new GateStream();
        using var log = MakeLog(queue, stream, out _);
        stream.Block();

        for (var i = 0; i < 100; i++)
        {
            log.RootSawmill.Info($"line {i}");
        }

        var dropped = (int) queue.Dropped;
        Assert.That(dropped, Is.InRange(1, 99));

        // Errors still fit when nothing else does.
        log.RootSawmill.Error("trouble");
        Assert.That(queue.Dropped, Is.EqualTo(dropped));

        log.RootSawmill.Info("line 100");
        Assert.That(queue.Dropped, Is.EqualTo(dropped + 1));

        stream.Open();
        Assert.That(queue.Flush());
        log.RootSawmill.Info("after");
        Assert.That(queue.Flush());

        var expected = Enumerable.Range(0, 100 - dropped).Select(i => $"Info root: line {i}").ToList();
        expected.Add($"Warning log: {dropped} lines dropped here because the log queue was full");
        expected.Add("Error root: trouble");
        expected.Add("Warning log: 1 lines dropped here because the log queue was full");
        expected.Add("Info root: after");
        Assert.That(stream.Lines, Is.EqualTo(expected));
    }

    [Test]
    public void FatalLineIsWrittenBeforeLogReturns()
    {
        using var queue = new LogWriteQueue();
        using var stream = new GateStream { Delay = TimeSpan.FromMilliseconds(100) };
        using var log = MakeLog(queue, stream, out _);

        log.RootSawmill.Info("before");
        log.RootSawmill.Log(LogLevel.Fatal, new InvalidOperationException("the cause"), "the end");

        Assert.That(stream.Lines.Take(2), Is.EqualTo(new[] { "Info root: before", "Fatal root: the end" }));
        Assert.That(stream.Text, Does.Contain("the cause"));
    }

    [Test]
    public void DisposeWritesTheQueueAndClosesTheOutput()
    {
        using var queue = new LogWriteQueue();
        using var stream = new GateStream { Delay = TimeSpan.FromMilliseconds(100) };
        var log = MakeLog(queue, stream, out var handler);

        for (var i = 0; i < 500; i++)
        {
            log.RootSawmill.Info($"line {i}");
        }

        log.Dispose();
        Assert.That(stream.Lines, Has.Count.EqualTo(500));
        Assert.That(stream.Closed);

        // A second dispose does nothing, and a closed handler takes no more lines.
        handler.Dispose();
        Assert.That(queue.Enqueue(handler, LogLevel.Fatal, "late"), Is.False);
    }

    [Test]
    public void StuckWriteHoldsUpFatalAndDisposeOnlyOnce()
    {
        var limit = TimeSpan.FromSeconds(2);
        using var queue = new LogWriteQueue(flushLimit: limit);
        using var stream = new GateStream();
        var log = MakeLog(queue, stream, out _);
        stream.Block();

        var watch = Stopwatch.StartNew();
        var ending = Task.Run(() =>
        {
            log.RootSawmill.Fatal("the end");
            log.RootSawmill.Fatal("still the end");
            log.Dispose();
        });

        Assert.That(ending.Wait(Patience), "A stuck write held up the exit.");
        Assert.That(watch.Elapsed, Is.InRange(limit * 0.9, limit * 2));
        Assert.That(stream.Closed, Is.False, "The output is still in use.");

        stream.Open();
        Assert.That(SpinWait.SpinUntil(() => queue.Length == 0, Patience));
        Assert.That(stream.Lines, Has.Count.EqualTo(2));
    }

    [Test]
    public void FailedWriteIsCountedAndNotThrownAtTheCaller()
    {
        // Enough lines to overflow the writer's buffer, so a write throws partway through them.
        const int lost = 200;

        using var queue = new LogWriteQueue();
        using var broken = new GateStream { Fail = true };
        using var working = new GateStream();
        using var log = MakeLog(queue, broken, out _);
        log.RootSawmill.AddHandler(new TestHandler(queue, working));

        broken.Block();

        Assert.DoesNotThrow(() =>
        {
            for (var i = 0; i < lost; i++)
            {
                log.RootSawmill.Error($"lost {i}");
            }
        });

        broken.Open();
        Assert.That(queue.Flush());
        Assert.That(queue.Failed, Is.EqualTo(lost));

        broken.Fail = false;
        log.RootSawmill.Error("kept");
        Assert.That(queue.Flush());

        Assert.That(broken.Lines, Is.EqualTo(new[] { "Error root: kept" }));
        Assert.That(working.Lines, Has.Count.EqualTo(lost + 1));
        Assert.That(queue.Failed, Is.EqualTo(lost));
    }

    [Test]
    public void FileLinesMatchTheStockHandler()
    {
        var directory = Path.Combine(TestContext.CurrentContext.WorkDirectory, Path.GetRandomFileName());
        var queued = Path.Combine(directory, "queued.txt");
        var stock = Path.Combine(directory, "stock.txt");

        try
        {
            using (var queue = new LogWriteQueue())
            using (var log = new LogManager())
            {
                log.RootSawmill.AddHandler(new QueuedFileLogHandler(queue, queued));
                log.RootSawmill.AddHandler(new FileLogHandler(stock));
                log.GetSawmill("a.b").Info("Moved {0} to {1}", 5, "ünïcödé 🚀");
                log.GetSawmill("a.b").Log(LogLevel.Error, new InvalidOperationException("why"), "Failed {Thing}", "x");
            }

            Assert.That(WithoutTimes(queued), Is.EqualTo(WithoutTimes(stock)));
            Assert.That(WithoutTimes(queued), Does.Contain("🚀"));
        }
        finally
        {
            Directory.Delete(directory, true);
        }

        static string WithoutTimes(string path)
        {
            // Each line starts with a round-trip timestamp.
            return new Regex(@"^\d{4}-\d\d-\d\dT\S+ ", RegexOptions.Multiline).Replace(File.ReadAllText(path), "");
        }
    }

    private static LogManager MakeLog(LogWriteQueue queue, Stream stream, out TestHandler handler)
    {
        var log = new LogManager();
        handler = new TestHandler(queue, stream);
        log.RootSawmill.AddHandler(handler);
        return log;
    }

    private sealed class TestHandler(LogWriteQueue queue, Stream stream)
        : QueuedLogHandler(queue, new StreamWriter(stream))
    {
        internal override string Format(LogLevel level, string sawmillName, string text)
        {
            return $"{level} {sawmillName}: {text}\n";
        }
    }

    /// <summary>
    /// Keeps what is written to it, and can hold a write up or fail it.
    /// </summary>
    private sealed class GateStream : Stream
    {
        private readonly MemoryStream _data = new();
        private readonly ManualResetEventSlim _gate = new(true);

        public readonly ManualResetEventSlim Entered = new(false);
        public TimeSpan Delay;
        public volatile bool Fail;
        public volatile bool Closed;

        public string Text
        {
            get
            {
                lock (_data)
                {
                    return Encoding.UTF8.GetString(_data.ToArray());
                }
            }
        }

        public List<string> Lines => Text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries).ToList();

        public void Block() => _gate.Reset();

        public void Open() => _gate.Set();

        public override void Write(byte[] buffer, int offset, int count)
        {
            Entered.Set();
            _gate.Wait();
            Thread.Sleep(Delay);

            if (Fail)
                throw new IOException("The pipe is broken.");

            lock (_data)
            {
                _data.Write(buffer, offset, count);
            }
        }

        protected override void Dispose(bool disposing)
        {
            Closed = true;
            _gate.Set();
            base.Dispose(disposing);
        }

        public override void Flush()
        {
        }

        public override bool CanRead => false;
        public override bool CanSeek => false;
        public override bool CanWrite => true;
        public override long Length => throw new NotSupportedException();
        public override long Position { get => throw new NotSupportedException(); set => throw new NotSupportedException(); }
        public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
        public override void SetLength(long value) => throw new NotSupportedException();
    }
}