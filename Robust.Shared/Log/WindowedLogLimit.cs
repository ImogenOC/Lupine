using System;
using System.Collections.Generic;

namespace Robust.Shared.Log;

/// <summary>
/// Lupine: keeps errors that repeat every tick from flooding the log. Each key is logged once a minute, and at most
/// <see cref="MaxKeys"/> of them. The rest are counted.
/// </summary>
/// <param name="what">What the errors are, in the plural, for the line that says how many were left out.</param>
internal sealed class WindowedLogLimit<TKey>(string what) where TKey : notnull
{
    private const int MaxKeys = 20;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(1);

    private readonly HashSet<TKey> _logged = new();
    private TimeSpan _windowEnd;
    private int _unlogged;

    /// <summary>
    /// Whether to log an error now. Can be called from any thread.
    /// </summary>
    /// <param name="sawmill">Gets the count of errors that were left out, once their window has passed.</param>
    public bool ShouldLog(ISawmill sawmill, TimeSpan realTime, TKey key)
    {
        var unlogged = 0;
        bool log;

        lock (_logged)
        {
            if (realTime >= _windowEnd)
            {
                unlogged = _unlogged;
                _windowEnd = realTime + Window;
                _unlogged = 0;
                _logged.Clear();
            }

            log = _logged.Count < MaxKeys && _logged.Add(key);
            if (!log)
                _unlogged++;
        }

        if (unlogged > 0)
            sawmill.Error($"{unlogged} more {what} were not logged.");

        return log;
    }
}
