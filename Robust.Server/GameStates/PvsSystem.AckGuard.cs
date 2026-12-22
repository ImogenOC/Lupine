using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Robust.Server.GameStates;

// Lupine: a reliable state counts as received once it is sent, so nothing noticed a client that had stopped taking
// states: each new one was built and queued for it, for as long as it answered pings. A client from which no new ack has
// come for net.pvs_ack_timeout is asked to reconnect. The time is counted in ticks, so a server that stood still doesn't
// hold that against its players. An ack is only the client's word; one that takes nothing and lies about it is noticed
// in NetManager (net.send_backlog_timeout).
internal sealed partial class PvsSystem
{
    /// <summary>How many times longer a client may take over its first ack: that one follows loading the whole view.</summary>
    internal const uint FirstAckFactor = 3;

    private float _ackTimeout;

    /// <summary>Disconnects clients that have taken no state for too long.</summary>
    private void DisconnectSilentClients()
    {
        if (_ackTimeout <= 0)
            return;

        var now = _gameTiming.CurTick.Value;
        var limit = (uint) (_ackTimeout * _gameTiming.TickRate);

        foreach (var session in _sessions)
        {
            // A session that was sent no state last tick, a new one included, starts its wait here.
            if (session.AckWaitChecked + 1 < now)
                session.AckWaitStart = now;

            session.AckWaitChecked = now;

            // From when the last ack arrived, not from the tick it was for: a first one may be for a tick long past.
            var waited = now - session.AckWaitStart;
            if (waited <= (session.LastClientAck == GameTick.Zero ? limit * FirstAckFactor : limit))
                continue;

            session.AckWaitStart = now;

            // ReSharper disable once ConditionIsAlwaysTrueOrFalseAccordingToNullableAPIContract
            if (session.Channel is null or DummyChannel)
                continue;

            Log.Warning($"Client {session.Session} has acked no state for {waited} ticks; disconnecting it so it reconnects.");
            session.Channel.Disconnect("Your game stopped receiving updates from the server. Please reconnect.");
        }
    }
}
