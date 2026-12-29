using System;
using Lidgren.Network;
using Prometheus;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Robust.Shared.Network;

// Lupine: ProcessPackets handles everything that has arrived, so without a limit one client decides how much of the game
// thread it gets. Each connection has a budget of messages, bytes and handler time per second (net.client_budget_*).
// Going over is counted and logged; with net.client_budget_enforce the client is also disconnected, and what else it
// sent is dropped unread. The entity manager handles network events later in the tick and reports their time here.
public sealed partial class NetManager
{
    private static readonly Counter OverBudget = Metrics.CreateCounter(
        "robust_net_client_over_budget_total",
        "Messages from clients that were over a net.client_budget_* limit, by limit",
        new CounterConfiguration { LabelNames = new[] { "limit" } });

    // Indexed by ClientLimit, so counting one doesn't look a label up.
    private static readonly Counter.Child[] OverBudgetBy =
    {
        OverBudget.WithLabels("none"),
        OverBudget.WithLabels("messages"),
        OverBudget.WithLabels("bytes"),
        OverBudget.WithLabels("transfer"),
        OverBudget.WithLabels("time"),
        OverBudget.WithLabels("size"),
    };

    private static readonly Histogram ClientMessages = Metrics.CreateHistogram(
        "robust_net_client_messages_per_second",
        "Messages each client sent, sampled per client about once a second, transfers left out",
        new HistogramConfiguration { Buckets = new double[] { 10, 20, 30, 40, 60, 80, 100, 150, 200, 300, 500, 1000, 3000 } });

    private static readonly Histogram ClientBytes = Metrics.CreateHistogram(
        "robust_net_client_bytes_per_second",
        "Bytes each client sent, sampled per client about once a second, transfers left out",
        new HistogramConfiguration { Buckets = Histogram.ExponentialBuckets(256, 2, 15) });

    private static readonly Histogram ClientSeconds = Metrics.CreateHistogram(
        "robust_net_client_handler_seconds_per_second",
        "Game thread time spent on each client's messages, sampled per client about once a second",
        new HistogramConfiguration { Buckets = Histogram.ExponentialBuckets(0.000_1, 2, 14) });

    private static readonly Counter HandlerErrors = Metrics.CreateCounter(
        "robust_net_client_handler_errors_total",
        "Exceptions that handling clients' messages threw, the ones too many to log included");

    /// <summary>Seconds within which a client's exceptions count towards net.client_error_limit.</summary>
    private const int ErrorWindow = 10;

    /// <summary>Seconds between log lines about one client that stays over its budget.</summary>
    private const int BudgetLogInterval = 60;

    private readonly ClientBudgetLimits _budgetLimits = new();
    private bool _budgetEnforced;

    private void InitializeClientBudget()
    {
        _config.OnValueChanged(CVars.NetClientBudgetEnforce, ClientBudgetChanged);
        _config.OnValueChanged(CVars.NetClientBudgetMessages, ClientBudgetChanged);
        _config.OnValueChanged(CVars.NetClientBudgetBytes, ClientBudgetChanged);
        _config.OnValueChanged(CVars.NetClientBudgetTransferBytes, ClientBudgetChanged);
        _config.OnValueChanged(CVars.NetClientBudgetTime, ClientBudgetChanged);
        _config.OnValueChanged(CVars.NetClientBudgetBurst, ClientBudgetChanged);
        _config.OnValueChanged(CVars.NetClientMessageMaxBytes, ClientBudgetChanged);
        UpdateClientBudget();
    }

    private void ShutdownClientBudget()
    {
        _config.UnsubValueChanged(CVars.NetClientBudgetEnforce, ClientBudgetChanged);
        _config.UnsubValueChanged(CVars.NetClientBudgetMessages, ClientBudgetChanged);
        _config.UnsubValueChanged(CVars.NetClientBudgetBytes, ClientBudgetChanged);
        _config.UnsubValueChanged(CVars.NetClientBudgetTransferBytes, ClientBudgetChanged);
        _config.UnsubValueChanged(CVars.NetClientBudgetTime, ClientBudgetChanged);
        _config.UnsubValueChanged(CVars.NetClientBudgetBurst, ClientBudgetChanged);
        _config.UnsubValueChanged(CVars.NetClientMessageMaxBytes, ClientBudgetChanged);
    }

    private void ClientBudgetChanged(bool _) => UpdateClientBudget();
    private void ClientBudgetChanged(int _) => UpdateClientBudget();
    private void ClientBudgetChanged(float _) => UpdateClientBudget();

    private void UpdateClientBudget()
    {
        _budgetEnforced = _config.GetCVar(CVars.NetClientBudgetEnforce);
        _budgetLimits.Messages = _config.GetCVar(CVars.NetClientBudgetMessages);
        _budgetLimits.Bytes = _config.GetCVar(CVars.NetClientBudgetBytes);
        _budgetLimits.TransferBytes = _config.GetCVar(CVars.NetClientBudgetTransferBytes);
        _budgetLimits.Seconds = _config.GetCVar(CVars.NetClientBudgetTime);
        _budgetLimits.BurstSeconds = _config.GetCVar(CVars.NetClientBudgetBurst);
        _budgetLimits.MessageBytes = _config.GetCVar(CVars.NetClientMessageMaxBytes);
    }

    /// <summary>Handles a data packet and counts the time it took towards its client's budget.</summary>
    /// <returns>Whether the packet can be recycled.</returns>
    private bool DispatchWithinBudget(NetIncomingMessage msg, byte preDecrypt)
    {
        if (!IsServer)
            return DispatchFromServer(msg, preDecrypt);

        // No channel until the login is through, which only ever takes the two packets it waits for.
        if (msg.SenderConnection == null || !_channels.TryGetValue(msg.SenderConnection, out var channel))
            return DispatchNetMessage(msg, preDecrypt);

        if (channel.Refused)
            return true;

        _handledType = null;
        var paused = GC.GetTotalPauseDuration();
        var start = Stopwatch.GetTimestamp();
        var recycle = true;
        try
        {
            recycle = DispatchNetMessage(msg, preDecrypt);
        }
        catch (Exception e)
        {
            // The whole batch has been taken from Lidgren by now, so letting this through would lose the rest of it.
            if (channel.AddHandlerError())
                _logger.Error($"{channel.RemoteEndPoint}: exception while handling a packet:\n{e}");
        }

        var elapsed = Stopwatch.GetTimestamp() - start;
        channel.AddHandlerTime(elapsed);
        WarnIfSlow(Stopwatch.GetElapsedTime(0, elapsed), paused);
        return recycle;
    }

    /// <summary>The type of the message that was handled last, or null if a packet didn't get that far.</summary>
    private Type? _handledType;

    /// <summary>Names a message whose handler took long; see <see cref="CVars.LogSlowCallbackMs"/>.</summary>
    private void WarnIfSlow(TimeSpan elapsed, TimeSpan pausedBefore)
    {
        // Nearly always, so the setting isn't looked up for every packet.
        if (elapsed.TotalMilliseconds < 5)
            return;

        var threshold = _config.GetCVar(CVars.LogSlowCallbackMs);
        if (threshold <= 0 || elapsed.TotalMilliseconds < threshold)
            return;

        var paused = GC.GetTotalPauseDuration() - pausedBefore;
        _logger.Info($"Message {_handledType?.Name ?? "(none)"} took {elapsed.TotalMilliseconds:F0} ms to handle, " +
            $"{paused.TotalMilliseconds:F0} of them paused by garbage collection.");
    }

    /// <summary>On a client: a throw doesn't lose the other packets of the batch, and nothing is counted.</summary>
    private bool DispatchFromServer(NetIncomingMessage msg, byte preDecrypt)
    {
        try
        {
            return DispatchNetMessage(msg, preDecrypt);
        }
        catch (Exception e)
        {
            _logger.Error($"{msg.SenderConnection?.RemoteEndPoint}: exception while handling a packet:\n{e}");
            return true;
        }
    }

    /// <summary>As <see cref="DispatchWithinBudget"/>, a throw here doesn't lose the other packets of the batch.</summary>
    private void HandleStatusChangedCaught(NetPeerData peer, NetIncomingMessage msg)
    {
        try
        {
            HandleStatusChanged(peer, msg);
        }
        catch (Exception e)
        {
            _logger.Error($"{msg.SenderConnection?.RemoteEndPoint}: exception while handling a status change:\n{e}");
        }
    }

    private void AddHandlerTime(NetChannel channel, long elapsed)
    {
        var now = Stopwatch.GetTimestamp();
        channel.SampleSeconds += (double) elapsed / Stopwatch.Frequency;
        CheckLimit(channel, channel.Budget.AddTime(now, elapsed, _budgetLimits), now);
    }

    // An exception costs over a hundred microseconds to throw and format, and its log lines push out others. A fault in
    // the game can make every message of an honest client throw, so disconnecting is left to net.client_budget_enforce.
    private bool AddHandlerError(NetChannel channel)
    {
        HandlerErrors.Inc();

        var limit = _config.GetCVar(CVars.NetClientErrorLimit);
        if (limit <= 0)
            return true;

        var now = Stopwatch.GetTimestamp();
        if (channel.Errors == 0 || Stopwatch.GetElapsedTime(channel.ErrorsStart, now).TotalSeconds > ErrorWindow)
        {
            channel.ErrorsStart = now;
            channel.Errors = 0;
        }

        channel.Errors++;
        if (channel.Errors <= limit)
            return true;

        if (channel.Errors > limit + 1 || channel.Refused)
            return false;

        _logger.Warning($"{channel.RemoteEndPoint} ({channel.UserName}) caused more than {limit} exceptions within " +
                        $"{ErrorWindow} s, {(_budgetEnforced ? "disconnecting it" : "not logging the rest of them")}.");

        if (_budgetEnforced)
        {
            channel.Refused = true;
            channel.Disconnect("Your game caused too many errors on the server. Please reconnect.");
        }

        return false;
    }

    /// <summary>Counts a message towards its client's budget before it is read. False if it has to be dropped.</summary>
    private bool CountMessage(NetChannel channel, MessageData entry, int bytes)
    {
        var now = Stopwatch.GetTimestamp();
        SampleUsage(channel, now);
        if (!entry.IsTransfer)
        {
            channel.SampleMessages++;
            channel.SampleBytes += bytes;
        }

        return CheckLimit(channel, channel.Budget.AddMessage(now, bytes, entry.IsTransfer, _budgetLimits), now);
    }

    private static void SampleUsage(NetChannel channel, long now)
    {
        var elapsed = (double) (now - channel.SampleStart) / Stopwatch.Frequency;
        if (elapsed < 1)
            return;

        if (channel.SampleStart != 0)
        {
            ClientMessages.Observe(channel.SampleMessages / elapsed);
            ClientBytes.Observe(channel.SampleBytes / elapsed);
            ClientSeconds.Observe(channel.SampleSeconds / elapsed);
        }

        channel.SampleStart = now;
        channel.SampleMessages = 0;
        channel.SampleBytes = 0;
        channel.SampleSeconds = 0;
    }

    /// <summary>
    /// Counts and logs a client that is over a limit, and disconnects it if the limits are enforced. False if its
    /// messages have to be dropped from here on.
    /// </summary>
    private bool CheckLimit(NetChannel channel, ClientLimit limit, long now)
    {
        if (limit == ClientLimit.None)
            return true;

        OverBudgetBy[(int) limit].Inc();
        if (channel.Refused)
            return false;

        if (_budgetEnforced || channel.BudgetLogged == 0
                            || Stopwatch.GetElapsedTime(channel.BudgetLogged, now).TotalSeconds >= BudgetLogInterval)
        {
            channel.BudgetLogged = now;
            var budget = channel.Budget;
            _logger.Warning($"{channel.RemoteEndPoint} ({channel.UserName}) is over its {limit} budget" +
                            $"{(_budgetEnforced ? ", disconnecting it" : "")}. Not yet drained: " +
                            $"{budget.Messages:F0} messages, {budget.Bytes:F0} bytes, " +
                            $"{budget.TransferBytes:F0} transfer bytes, {budget.Seconds:F2} s of handler time.");
        }

        if (!_budgetEnforced)
            return true;

        channel.Refused = true;
        channel.Disconnect("Your game sent more than this server accepts from one player. Please reconnect.");
        return false;
    }
}
