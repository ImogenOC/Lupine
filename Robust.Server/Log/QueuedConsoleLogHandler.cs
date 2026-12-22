using System;
using System.IO;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading;
using Robust.Shared.Log;
using Robust.Shared.Utility;

namespace Robust.Server.Log;

/// <summary>
/// Lupine: prints the same lines as <see cref="ConsoleLogHandler"/> through a <see cref="LogWriteQueue"/>.
/// </summary>
internal sealed class QueuedConsoleLogHandler : QueuedLogHandler
{
    private const int BufferSize = 32 * 1024;

    private static QueuedConsoleLogHandler? _installed;

    private readonly LogWriteQueue _queue;

    internal QueuedConsoleLogHandler(LogWriteQueue queue, Stream stream)
        : base(queue, new StreamWriter(stream, EncodingHelpers.UTF8, BufferSize))
    {
        _queue = queue;
    }

    /// <summary>
    /// Adds the server's console handler to the root sawmill.
    /// </summary>
    public static void Install(ISawmill root)
    {
        // Sets the console to UTF-8 and turns colours on. It has to come first: on Windows, a stream opened while the
        // encoding is UTF-16 takes its bytes as UTF-16 from then on.
        RuntimeHelpers.RunClassConstructor(typeof(ConsoleLogHandler).TypeHandle);

        _installed = new QueuedConsoleLogHandler(LogWriteQueue.Shared, System.Console.OpenStandardOutput());
        root.AddHandler(_installed);
    }

    /// <summary>
    /// Puts the stock handler back in place of the installed one, after writing out what it has queued.
    /// </summary>
    public static void ReplaceWithStock(ISawmill root)
    {
        if (_installed is not { } handler)
            return;

        _installed = null;
        root.RemoveHandler(handler);
        handler.Dispose();
        root.AddHandler(new ConsoleLogHandler());
    }

    /// <summary>
    /// Prints a line that belongs to no sawmill, through the queue if it is in use.
    /// </summary>
    public static void WriteLine(string text)
    {
        if (_installed is not { } handler)
            System.Console.WriteLine(text);
        else if (!handler._queue.Enqueue(handler, LogLevel.Error, text + Environment.NewLine))
            WriteLineUnqueued(text);
    }

    /// <summary>
    /// Prints a line past the queue, for when the log is already closed. Gives up on a console that is stuck.
    /// </summary>
    public static void WriteLineUnqueued(string text)
    {
        var thread = new Thread(() =>
        {
            try
            {
                System.Console.WriteLine(text);
            }
            catch (IOException)
            {
                // The console has gone.
            }
        })
        {
            IsBackground = true,
            Name = "Last words",
        };

        thread.Start();
        thread.Join(LogWriteQueue.DefaultFlushLimit);
    }

    internal override string Format(LogLevel level, string sawmillName, string text)
    {
        return $"{ConsoleLogHandler.LogLevelToString(level)}{sawmillName}: {text}{Environment.NewLine}";
    }

    internal override void Write(string line)
    {
        // A console that refused UTF-8 needs .NET to convert the text.
        if (System.Console.OutputEncoding.CodePage == Encoding.UTF8.CodePage)
            base.Write(line);
        else
            System.Console.Write(line);
    }
}