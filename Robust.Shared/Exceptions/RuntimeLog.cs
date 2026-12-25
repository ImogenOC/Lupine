using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Text;
using Robust.Shared.IoC;
using Robust.Shared.Log;

namespace Robust.Shared.Exceptions
{
    internal sealed partial class RuntimeLog : IRuntimeLog, IPostInjectInit
    {
        [Dependency] private ILogManager _logManager = default!;

        /// <summary>Lupine: exceptions kept for <see cref="Display"/>. They hold on to whatever they refer to.</summary>
        internal const int MaxKept = 1000;

        // Lupine: queues, so the oldest one goes when there are too many. _order has the type of each, oldest first.
        private readonly Dictionary<Type, Queue<LoggedException>> exceptions = new();
        private readonly Queue<Type> _order = new();

        // Lupine: parallel jobs log here from several threads at once.
        private readonly object _lock = new();
        private ISawmill _sawmill = default!;

        /// <inheritdoc />
        public int ExceptionCount { get; private set; }

        public void LogException(Exception exception, string? catcher=null)
        {
            lock (_lock)
            {
                if (!exceptions.TryGetValue(exception.GetType(), out var list))
                {
                    list = new Queue<LoggedException>();
                    exceptions[exception.GetType()] = list;
                }

                list.Enqueue(new LoggedException(exception, DateTime.Now, catcher));
                _order.Enqueue(exception.GetType());
                ExceptionCount++;

                if (_order.Count > MaxKept)
                    exceptions[_order.Dequeue()].Dequeue();
            }

            if (catcher != null)
            {
                _sawmill.Log(LogLevel.Error, exception, "Caught exception in {Catcher}", catcher);
            }
            else
            {
                _sawmill.Log(LogLevel.Error, exception, "Caught exception");
            }
        }

        public string Display()
        {
            lock (_lock)
            {
                return DisplayLocked();
            }
        }

        private string DisplayLocked()
        {
            var ret = new StringBuilder();
            if (ExceptionCount > MaxKept)
                ret.AppendLine($"{ExceptionCount} exceptions, of which the last {MaxKept} are kept");

            foreach (var (type, list) in exceptions)
            {
                if (list.Count == 0) // Lupine
                    continue;

                ret.AppendLine($"{list.Count} exception {(exceptions[type].Count > 1 ? "s" : "")} {type}");
                foreach (var logged in list)
                {
                    var e = logged.Exception;
                    var t = logged.Time;
                    ret.AppendLine($"Exception in {e.TargetSite}, at {t.ToString(CultureInfo.InvariantCulture)}:");
                    ret.AppendLine($"Message: {e.Message}");
                    ret.AppendLine($"Catcher: {logged.Catcher}");
                    ret.AppendLine($"Stack trace: {e.StackTrace}");
                    if (e.Data.Count > 0)
                    {
                        ret.AppendLine("Additional data:");
                        foreach (var x in e.Data)
                        {
                            if (x is DictionaryEntry entry)
                            {
                                ret.AppendLine($"{entry.Key}: {entry.Value}");
                            }
                        }
                    }
                }
            }
            return ret.ToString();
        }

        void IPostInjectInit.PostInject()
        {
            _sawmill = _logManager.GetSawmill("runtime");
        }

        private sealed class LoggedException
        {
            public Exception Exception { get; }
            public DateTime Time { get; }
            public string? Catcher { get; }

            public LoggedException(Exception exception, DateTime time, string? catcher)
            {
                Exception = exception;
                Time = time;
                Catcher = catcher;
            }
        }
    }

    /// <summary>
    ///     The runtime log is responsible for the logging of exceptions, to prevent the game crashing entirely.
    /// </summary>
    /// <remarks>
    ///     The term "runtime" dates back to BYOND, in which an exception is called a "runtime error".
    ///     As such, what we call exceptions is called a "runtime" in BYOND.
    /// </remarks>
    [NotContentImplementable]
    public interface IRuntimeLog
    {
        /// <summary>Exceptions logged so far, including ones no longer kept for <see cref="Display"/>.</summary>
        int ExceptionCount { get; }

        void LogException(Exception exception, string? catcher=null);

        string Display();
    }
}
