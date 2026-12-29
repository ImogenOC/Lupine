using System;
using System.Runtime.CompilerServices;
using System.Threading;
using System.Threading.Channels;
using System.Threading.Tasks;
using Robust.Shared.Exceptions;
using Stopwatch = System.Diagnostics.Stopwatch; // Lupine

namespace Robust.Shared.Asynchronous
{
    internal sealed class RobustSynchronizationContext : SynchronizationContext
    {
        // Used only on release.
        // ReSharper disable once NotAccessedField.Local
        private readonly IRuntimeLog _runtimeLog;

        public RobustSynchronizationContext(IRuntimeLog runtimeLog)
        {
            _runtimeLog = runtimeLog;

            var channel = Channel.CreateUnbounded<Mail>(new UnboundedChannelOptions
            {
                SingleReader = true,
                SingleWriter = false,
                // For unblocking continuations.
                AllowSynchronousContinuations = true
            });

            _channelReader = channel.Reader;
            _channelWriter = channel.Writer;
        }

        private readonly ChannelReader<Mail> _channelReader;
        private readonly ChannelWriter<Mail> _channelWriter;

        public override void Send(SendOrPostCallback d, object? state)
        {
            if (Current != this)
            {
                // Being invoked from another thread?
                // If this not implemented exception starts being a problem I'll fix it but right now I'd rather err on the side of caution,
                // so that if cross thread usage is required I have a test case, instead of a data race.
                throw new NotImplementedException();
            }

            d(state);
        }

        public override void Post(SendOrPostCallback d, object? state)
        {
            _channelWriter.TryWrite(new Mail(d, state));
        }

        // Lupine: what took a long time on the main thread; see CVars.LogSlowCallbackMs.
        private TimeSpan _slowThreshold;
        private SlowCallbackHandler? _slowHandler;

        /// <param name="name">The callback, or the async method that it continues.</param>
        /// <param name="elapsed">How long it took.</param>
        /// <param name="paused">How much of that garbage collection paused it.</param>
        internal delegate void SlowCallbackHandler(string name, TimeSpan elapsed, TimeSpan paused);

        /// <summary>
        /// Lupine: calls <paramref name="handler"/> after each callback that took at least <paramref name="threshold"/>, or
        /// never if that is zero or less.
        /// </summary>
        internal void WatchSlowCallbacks(TimeSpan threshold, SlowCallbackHandler handler)
        {
            _slowThreshold = threshold;
            _slowHandler = threshold > TimeSpan.Zero ? handler : null;
        }

        /// <summary>Lupine: what a posted callback runs.</summary>
        private static string Describe(Mail mail)
        {
            // Tasks and RunOnMainThread post a callback of their own, with the one to run as its state.
            var callback = mail.State as Delegate ?? mail.Callback;

            // The rest of an async method is a method of the generic box around its state machine.
            if (callback.Target?.GetType() is { IsGenericType: true } box)
            {
                foreach (var argument in box.GetGenericArguments())
                {
                    if (typeof(IAsyncStateMachine).IsAssignableFrom(argument))
                        return argument.ToString();
                }
            }

            return $"{callback.Method.DeclaringType}.{callback.Method.Name}";
        }

        public void ProcessPendingTasks()
        {
            while (_channelReader.TryRead(out var task))
            {
                // Lupine
                var handler = _slowHandler;
                var start = handler == null ? 0 : Stopwatch.GetTimestamp();
                var paused = handler == null ? default : GC.GetTotalPauseDuration();

#if EXCEPTION_TOLERANCE
                try
#endif
                {
                    task.Callback(task.State);
                }
#if EXCEPTION_TOLERANCE
                catch (Exception e)
                {
                    _runtimeLog.LogException(e, "Async Queued Callback");
                }
#endif

                // Lupine
                if (handler != null && Stopwatch.GetElapsedTime(start) is var elapsed && elapsed >= _slowThreshold)
                    handler(Describe(task), elapsed, GC.GetTotalPauseDuration() - paused);
            }
        }

        public ValueTask<bool> WaitOnPendingTasks()
        {
            return _channelReader.WaitToReadAsync();
        }

        private record struct Mail(SendOrPostCallback Callback, object? State);
    }
}
