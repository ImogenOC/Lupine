using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Threading;
using Prometheus;
using Robust.Shared;
using Robust.Shared.Log;

namespace Robust.Server.Log;

/// <summary>
/// Lupine: holds rendered log lines until one background thread has written them, so a thread that logs never waits
/// for the console or the disk. Off with <see cref="CVars.LogWriterThread"/>.
/// </summary>
/// <remarks>
/// When the queue is full, new lines are dropped rather than old ones. The lines already queued lead up to whatever
/// blocked the writer, and the notice of the drop then sits exactly where the gap is. Error and fatal lines keep their
/// place in the order and get extra room instead: moving them ahead would put them before the lines that explain them.
/// </remarks>
internal sealed class LogWriteQueue : IDisposable
{
    /// <summary>How long a fatal line, a closing handler or the exiting process waits for the queue to be written.</summary>
    public static readonly TimeSpan DefaultFlushLimit = TimeSpan.FromSeconds(5);

    private const int DefaultCapacity = 4 * 1024 * 1024;

    // Characters charged for each line on top of its text, so that a flood of short lines is bounded too.
    private const int LineOverhead = 64;

    // Most lines written before progress is recorded.
    private const int MaxChunk = 256;

    private static readonly long WindowLength = 60 * Stopwatch.Frequency;

    private static readonly Gauge QueueLines = Metrics.CreateGauge(
        "robust_log_queue_lines",
        "Log lines waiting to be written to the console or the log file");

    private static readonly Counter DroppedLines = Metrics.CreateCounter(
        "robust_log_dropped_lines_total",
        "Log lines never written, because the queue was full or the write failed",
        new CounterConfiguration { LabelNames = new[] { "reason" } });

    private static readonly Gauge LongestWriteSeconds = Metrics.CreateGauge(
        "robust_log_longest_write_seconds",
        "The longest write to the console or the log file in the last one to two minutes, one still running included");

    private static readonly Counter.Child DroppedFull = DroppedLines.WithLabels("full");
    private static readonly Counter.Child DroppedFailed = DroppedLines.WithLabels("failed");

    private static readonly Lazy<LogWriteQueue> SharedQueue = new(CreateShared);

    /// <summary>The queue every handler of this process writes through.</summary>
    public static LogWriteQueue Shared => SharedQueue.Value;

    private readonly int _capacity;
    private readonly TimeSpan _flushLimit;
    private readonly Thread _thread;

    // Guards everything below. Never held during a write.
    private readonly object _lock = new();
    private List<Line> _pending = new();
    private readonly List<QueuedLogHandler> _dropping = new();
    private long _queuedChars;
    private long _accepted;
    private long _done;
    private long _dropped;
    private long _failed;
    private bool _stuck;
    private bool _stopping;

    private long _writeStarted;
    private long _windowStarted = Stopwatch.GetTimestamp();
    private long _windowLongest;
    private long _previousLongest;

    // Only the writer thread uses this.
    private readonly List<QueuedLogHandler> _chunkHandlers = new();

    public LogWriteQueue(int capacity = DefaultCapacity, TimeSpan? flushLimit = null)
    {
        _capacity = capacity;
        _flushLimit = flushLimit ?? DefaultFlushLimit;
        _thread = new Thread(Run) { IsBackground = true, Name = "Log writer" };
        _thread.Start();
    }

    /// <summary>Lines accepted but not yet written.</summary>
    public long Length
    {
        get
        {
            lock (_lock)
            {
                return _accepted - _done;
            }
        }
    }

    /// <summary>Lines refused because the queue was full.</summary>
    public long Dropped
    {
        get
        {
            lock (_lock)
            {
                return _dropped;
            }
        }
    }

    /// <summary>Lines lost because writing them failed.</summary>
    public long Failed
    {
        get
        {
            lock (_lock)
            {
                return _failed;
            }
        }
    }

    /// <summary>The longest write in the last one to two minutes, one still running included.</summary>
    public TimeSpan LongestWrite
    {
        get
        {
            lock (_lock)
            {
                var now = Stopwatch.GetTimestamp();
                RollWindow(now);
                var running = _writeStarted == 0 ? 0 : now - _writeStarted;
                var longest = Math.Max(running, Math.Max(_windowLongest, _previousLongest));
                return Stopwatch.GetElapsedTime(0, longest);
            }
        }
    }

    private static LogWriteQueue CreateShared()
    {
        var queue = new LogWriteQueue();

        // The writer is a background thread, which the runtime ends without waiting for it.
        AppDomain.CurrentDomain.ProcessExit += (_, _) => queue.Flush();

        Metrics.DefaultRegistry.AddBeforeCollectCallback(() =>
        {
            QueueLines.Set(queue.Length);
            LongestWriteSeconds.Set(queue.LongestWrite.TotalSeconds);
        });

        return queue;
    }

    /// <summary>
    /// Queues a line, or drops and counts it if there is no room. Never waits for a write.
    /// </summary>
    /// <returns>False if the handler is closed.</returns>
    public bool Enqueue(QueuedLogHandler handler, LogLevel level, string text)
    {
        // Fatal lines get the most room, so one that ends the process fits even behind a flood of errors.
        var room = level switch
        {
            LogLevel.Fatal => _capacity + _capacity / 2,
            LogLevel.Error => _capacity + _capacity / 4,
            _ => _capacity,
        };

        lock (_lock)
        {
            if (handler.Closed)
                return false;

            if (_queuedChars >= room)
            {
                if (handler.DroppedLines++ == 0)
                    _dropping.Add(handler);

                _dropped++;
                DroppedFull.Inc();
                return true;
            }

            if (handler.DroppedLines > 0)
            {
                _dropping.Remove(handler);
                AddDropNotice(handler);
            }

            Add(handler, text);
            return true;
        }
    }

    /// <summary>
    /// Waits until every line queued so far is written, or the time limit is up. After a wait has run out, later calls
    /// return at once until a write finishes, so a stuck console costs an exiting server one wait and not several.
    /// </summary>
    /// <returns>Whether everything was written.</returns>
    public bool Flush()
    {
        // The writer can't wait for itself.
        if (Thread.CurrentThread == _thread)
            return false;

        lock (_lock)
        {
            // Lines dropped just before the end would otherwise go unmentioned.
            AddDropNotices();

            var target = _accepted;
            var started = Stopwatch.GetTimestamp();

            while (_done < target)
            {
                if (_stuck)
                    return false;

                var left = _flushLimit - Stopwatch.GetElapsedTime(started);
                if (left <= TimeSpan.Zero)
                {
                    _stuck = true;
                    return false;
                }

                Monitor.Wait(_lock, left);
            }

            return true;
        }
    }

    /// <summary>
    /// Stops taking lines from a handler, then waits like <see cref="Flush"/>.
    /// </summary>
    /// <returns>Whether the handler's output is no longer in use.</returns>
    public bool Close(QueuedLogHandler handler)
    {
        lock (_lock)
        {
            if (handler.Closed)
                return false;

            handler.Closed = true;
        }

        return Flush();
    }

    /// <summary>
    /// Ends the writer thread once the queue is written.
    /// </summary>
    public void Dispose()
    {
        lock (_lock)
        {
            _stopping = true;
            Monitor.PulseAll(_lock);
        }
    }

    private void Add(QueuedLogHandler handler, string text)
    {
        _pending.Add(new Line(handler, text));
        _queuedChars += text.Length + LineOverhead;
        _accepted++;

        // The writer only sleeps while nothing is pending.
        if (_pending.Count == 1)
            Monitor.PulseAll(_lock);
    }

    private void AddDropNotices()
    {
        foreach (var handler in _dropping)
        {
            AddDropNotice(handler);
        }

        _dropping.Clear();
    }

    private void AddDropNotice(QueuedLogHandler handler)
    {
        var count = handler.DroppedLines;
        handler.DroppedLines = 0;
        Add(handler, handler.Format(LogLevel.Warning, "log", $"{count} lines dropped here because the log queue was full"));
    }

    private void Run()
    {
        var batch = new List<Line>();
        while (true)
        {
            lock (_lock)
            {
                // Everything taken last time is written, so there is room to say what was dropped.
                AddDropNotices();

                while (_pending.Count == 0)
                {
                    if (_stopping)
                        return;

                    Monitor.Wait(_lock);
                }

                (batch, _pending) = (_pending, batch);
            }

            for (var start = 0; start < batch.Count; start += MaxChunk)
            {
                WriteChunk(batch, start, Math.Min(start + MaxChunk, batch.Count));
            }

            batch.Clear();
        }
    }

    /// <summary>
    /// Writes a range of lines with one flush for each handler. Lines keep their order within a handler.
    /// </summary>
    private void WriteChunk(List<Line> batch, int start, int end)
    {
        _chunkHandlers.Clear();
        long chars = 0;
        for (var i = start; i < end; i++)
        {
            var line = batch[i];
            chars += line.Text.Length + LineOverhead;
            if (!_chunkHandlers.Contains(line.Handler))
                _chunkHandlers.Add(line.Handler);
        }

        foreach (var handler in _chunkHandlers)
        {
            WriteLines(handler, batch, start, end);
        }

        lock (_lock)
        {
            _queuedChars -= chars;
            _done += end - start;
            _stuck = false;
            Monitor.PulseAll(_lock);
        }
    }

    private void WriteLines(QueuedLogHandler handler, List<Line> batch, int start, int end)
    {
        lock (_lock)
        {
            _writeStarted = Stopwatch.GetTimestamp();
        }

        var failed = 0;
        try
        {
            for (var i = start; i < end; i++)
            {
                if (batch[i].Handler == handler)
                    handler.Write(batch[i].Text);
            }

            handler.FlushWriter();
        }
        catch (Exception)
        {
            // The console has gone or the disk is full. There is nowhere left to say so but the metric, and the other
            // handlers still have lines to write. All of the handler's lines in this range count, since the ones after
            // the failure are skipped and the ones before it may still have been in the writer's buffer.
            for (var i = start; i < end; i++)
            {
                if (batch[i].Handler == handler)
                    failed++;
            }

            DroppedFailed.Inc(failed);
        }

        lock (_lock)
        {
            _failed += failed;
            var now = Stopwatch.GetTimestamp();
            RollWindow(now);
            _windowLongest = Math.Max(_windowLongest, now - _writeStarted);
            _writeStarted = 0;
        }
    }

    private void RollWindow(long now)
    {
        var age = now - _windowStarted;
        if (age < WindowLength)
            return;

        _previousLongest = age < 2 * WindowLength ? _windowLongest : 0;
        _windowLongest = 0;
        _windowStarted = now;
    }

    private readonly record struct Line(QueuedLogHandler Handler, string Text);
}