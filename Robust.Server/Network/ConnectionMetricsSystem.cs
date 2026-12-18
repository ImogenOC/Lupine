using System;
using System.Collections.Generic;
using Prometheus;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Network;
using Robust.Shared.Timing;

namespace Robust.Server.Network;

/// <summary>
/// Lupine: samples every connection's ping and resends each <see cref="CVars.NetConnectionMetricsInterval"/> seconds.
/// The robust_net_resent_* counters add every connection together, so one player on a bad link looks like a fault in
/// the engine; a spread over connections tells the two apart. No player is named.
/// </summary>
internal sealed class ConnectionMetricsSystem : EntitySystem
{
    [Dependency] private IConfigurationManager _cfg = default!;
    [Dependency] private IGameTiming _timing = default!;
    [Dependency] private INetManager _net = default!;

    /// <summary>Connections that sent fewer messages than this since the last sample have no resend share.</summary>
    private const int MinMessages = 20;

    private static readonly Histogram RoundTrip = Metrics.CreateHistogram(
        "robust_net_connection_rtt_seconds",
        "Round trip time of each connection, sampled every net.connection_metrics_interval",
        new HistogramConfiguration
        {
            Buckets = new[] { 0.01, 0.02, 0.03, 0.05, 0.075, 0.1, 0.15, 0.2, 0.3, 0.5, 1, 2, 5 },
        });

    private static readonly Histogram ResentShare = Metrics.CreateHistogram(
        "robust_net_connection_resent_ratio",
        "Messages sent again over messages sent to each connection since the last sample",
        new HistogramConfiguration
        {
            Buckets = new[] { 0, 0.001, 0.0025, 0.005, 0.01, 0.02, 0.05, 0.1, 0.2, 0.5, 1 },
        });

    private Dictionary<INetChannel, (long Sent, long Resent)> _last = new();
    private Dictionary<INetChannel, (long Sent, long Resent)> _now = new();
    private TimeSpan _interval;
    private TimeSpan _next;

    public override void Initialize()
    {
        base.Initialize();
        Subs.CVar(_cfg, CVars.NetConnectionMetricsInterval, v => _interval = TimeSpan.FromSeconds(v), true);
    }

    public override void Update(float frameTime)
    {
        if (_interval <= TimeSpan.Zero || _timing.RealTime < _next)
            return;

        _next = _timing.RealTime + _interval;
        Sample();
    }

    /// <summary>Samples every connection now. Returns how many there were, for tests.</summary>
    internal int Sample()
    {
        _now.Clear();
        var count = 0;
        foreach (var channel in _net.Channels)
        {
            if (!channel.IsConnected)
                continue;

            count++;
            // Negative until the first ping has been answered.
            if (channel.Ping >= 0)
                RoundTrip.Observe(channel.Ping / 1000.0);

            if (_net is not NetManager net || !net.TryGetChannelResends(channel, out var sent, out var resent))
                continue;

            _now[channel] = (sent, resent);
            if (_last.TryGetValue(channel, out var last) && Share(last, (sent, resent)) is { } share)
                ResentShare.Observe(share);
        }

        // Connections that have gone are in the old table only, and go with it.
        (_last, _now) = (_now, _last);
        return count;
    }

    /// <summary>The share of messages sent again between two readings, or null when too few were sent to say.</summary>
    internal static double? Share((long Sent, long Resent) before, (long Sent, long Resent) after)
    {
        var sent = after.Sent - before.Sent;
        if (sent < MinMessages)
            return null;

        return Math.Clamp((double) (after.Resent - before.Resent) / sent, 0, 1);
    }
}
