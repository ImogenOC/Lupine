using System;
using System.IO;
using Robust.Shared.Log;
using Robust.Shared.Utility;

namespace Robust.Server.Log;

/// <summary>
/// Lupine: writes the same lines as <see cref="FileLogHandler"/> through a <see cref="LogWriteQueue"/>.
/// </summary>
internal sealed class QueuedFileLogHandler : QueuedLogHandler
{
    public QueuedFileLogHandler(LogWriteQueue queue, string path) : base(queue, Open(path))
    {
    }

    private static StreamWriter Open(string path)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return new StreamWriter(
            new FileStream(path, FileMode.Append, FileAccess.Write, FileShare.Read | FileShare.Delete),
            EncodingHelpers.UTF8);
    }

    internal override string Format(LogLevel level, string sawmillName, string text)
    {
        return $"{DateTime.Now:o} [{LogMessage.LogLevelToName(level)}] {sawmillName}: {text}{Environment.NewLine}";
    }
}