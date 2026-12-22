using System;
using Lidgren.Network;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Robust.Shared.Network;

// Lupine: a reliable message waits in memory until the client has acknowledged enough of the ones before it, and Lidgren
// doesn't limit how many wait. A client that acknowledges nothing but answers pings kept its connection and grew that
// queue for good. Once a second this looks at every reliable channel that has more to send than it has room for, and a
// client that has acknowledged nothing on one of them for net.send_backlog_timeout checks in a row has to reconnect. A
// slow line that is busy with a large download still acknowledges what it gets, so it stays. Checks are counted, not
// time, so a server that stood still counts it once.
public sealed partial class NetManager
{
    private long _backlogChecked;
    private readonly int[] _backlogNow = new int[NetConnectionBacklog.Channels];

    private void CheckSendBacklogs()
    {
        if (!IsServer)
            return;

        var now = Stopwatch.GetTimestamp();
        if (Stopwatch.GetElapsedTime(_backlogChecked, now).TotalSeconds < 1)
            return;

        _backlogChecked = now;

        var timeout = _config.GetCVar(CVars.NetSendBacklogTimeout);
        if (timeout <= 0)
            return;

        foreach (var channel in _channels.Values)
        {
            if (!channel.IsConnected || !IsStalled(channel, timeout))
                continue;

            _logger.Warning($"{channel.RemoteEndPoint} ({channel.UserName}) acknowledged none of the messages waiting " +
                            $"for it for {timeout} s; disconnecting it so it reconnects.");
            channel.Backlog = null;
            channel.Disconnect("Your connection stopped receiving from the server. Please reconnect.");
        }
    }

    /// <summary>Whether a channel of this client has waited for the same message for more checks than allowed.</summary>
    private bool IsStalled(NetChannel channel, int timeout)
    {
        NetConnectionBacklog.Read(channel.Connection, _backlogNow);

        // Most clients never have anything waiting.
        var before = channel.Backlog;
        if (before == null)
        {
            if (!_backlogNow.AsSpan().ContainsAnyExcept(NetConnectionBacklog.HasRoom))
                return false;

            before = channel.Backlog = new (int WaitingFor, int Checks)[NetConnectionBacklog.Channels];
            Array.Fill(before, (NetConnectionBacklog.HasRoom, 0));
        }

        var stalled = false;
        for (var i = 0; i < before.Length; i++)
        {
            var waitingFor = _backlogNow[i];
            if (waitingFor == NetConnectionBacklog.HasRoom || waitingFor != before[i].WaitingFor)
                before[i] = (waitingFor, 0);
            else if (++before[i].Checks >= timeout)
                stalled = true;
        }

        return stalled;
    }
}
