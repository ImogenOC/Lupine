using System;
using System.IO;
using Robust.Shared.Log;
using Serilog.Events;

namespace Robust.Server.Log;

/// <summary>
/// Lupine: a log handler that renders each line on the calling thread and leaves the writing to a
/// <see cref="LogWriteQueue"/>.
/// </summary>
internal abstract class QueuedLogHandler : ILogHandler, IDisposable
{
    private readonly LogWriteQueue _queue;
    private readonly TextWriter _writer;

    /// <summary>Lines dropped since the last notice of it. Guarded by the queue's lock.</summary>
    internal int DroppedLines;

    /// <summary>Set once no more lines are taken. Guarded by the queue's lock.</summary>
    internal bool Closed;

    protected QueuedLogHandler(LogWriteQueue queue, TextWriter writer)
    {
        _queue = queue;
        _writer = writer;
    }

    public void Log(string sawmillName, LogEvent message)
    {
        var level = message.Level.ToRobust();
        var text = message.RenderMessage();
        if (message.Exception != null)
            text = $"{text}{Environment.NewLine}{message.Exception}";

        _queue.Enqueue(this, level, Format(level, sawmillName, text));

        // The process may be about to end.
        if (level >= LogLevel.Fatal)
            _queue.Flush();
    }

    /// <summary>
    /// Builds the whole text of a line, line break included.
    /// </summary>
    internal abstract string Format(LogLevel level, string sawmillName, string text);

    /// <summary>
    /// Writes a formatted line. Only the queue's thread calls this.
    /// </summary>
    internal virtual void Write(string line)
    {
        _writer.Write(line);
    }

    /// <summary>
    /// Pushes written lines out. Only the queue's thread calls this.
    /// </summary>
    internal void FlushWriter()
    {
        _writer.Flush();
    }

    /// <summary>
    /// Writes out what is queued and closes the output. If that takes too long the output is left open, since the
    /// queue's thread is still using it.
    /// </summary>
    public void Dispose()
    {
        if (!_queue.Close(this))
            return;

        try
        {
            _writer.Dispose();
        }
        catch (IOException)
        {
            // The console or the disk has gone, and there is nothing left to write.
        }
    }
}