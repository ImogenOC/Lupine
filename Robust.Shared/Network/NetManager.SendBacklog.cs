using Lidgren.Network;
using Stopwatch = System.Diagnostics.Stopwatch;

namespace Robust.Shared.Network;

// Lupine: a reliable message waits in memory until the client has acknowledged enough of the ones before it, and Lidgren
// doesn't limit how many wait. A client that acknowledges nothing but answers pings kept its connection and grew that
// queue for good; one whose line is slower than what it is sent got ever later messages. Once a second this looks
// whether each client has room, and one that hasn't had any for net.send_backlog_timeout checks in a row has to
// reconnect. Checks are counted, not time, so a server that stood still counts it once.
public sealed partial class NetManager
{
    private long _backlogChecked;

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
            // Joining sends megabytes at once, which a slow line is allowed to take its time over.
            if (!channel.IsHandshakeComplete || !channel.IsConnected || HasRoom(channel))
            {
                channel.BacklogChecks = 0;
                continue;
            }

            if (++channel.BacklogChecks <= timeout)
                continue;

            channel.BacklogChecks = 0;
            _logger.Warning($"{channel.RemoteEndPoint} ({channel.UserName}) had messages waiting to be sent for " +
                            $"{timeout} s; disconnecting it so it reconnects.");
            channel.Disconnect("Your connection can't keep up with the server. Please reconnect.");
        }
    }

    /// <summary>Game states and commands go unordered, network events and chat ordered.</summary>
    private static bool HasRoom(NetChannel channel)
    {
        return channel.CanSendImmediately(NetDeliveryMethod.ReliableUnordered, 0)
               && channel.CanSendImmediately(NetDeliveryMethod.ReliableOrdered, 0);
    }
}
