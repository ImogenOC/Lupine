using System;
using Robust.Shared;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Robust.Server.GameStates;

// Lupine: a stock client that has received a full state but can't apply it keeps acking newer states, yet never takes
// another full state in place of the one it holds (GameStateProcessor.AddNewState). Its game stays frozen, so every
// request it sends carries the same last applied tick, and it sends one every 10 seconds; each makes the server rebuild
// that player's PVS data. Live, one client did this for three hours. Once it has asked from the same tick more than
// net.pvs_full_state_repeat_limit times, at least net.pvs_full_state_repeat_interval apart, it is disconnected and
// asked to reconnect, which starts it from a clean state.
internal sealed partial class PvsSystem
{
    /// <summary>
    /// Counts spaced-out full-state requests from the same tick and disconnects a client stuck in that loop.
    /// True if it was disconnected.
    /// </summary>
    private bool IsStuckOnFullState(ICommonSession session, PvsSession pvsSession, GameTick tick)
    {
        var limit = _configManager.GetCVar(CVars.NetPvsFullStateRepeatLimit);
        if (limit <= 0)
            return false;

        var now = _gameTiming.RealTime;
        if (tick != pvsSession.FullStateRequestTick)
        {
            pvsSession.FullStateRequestTick = tick;
            pvsSession.FullStateRequestRepeats = 1;
            pvsSession.FullStateRequestCounted = now;
            return false;
        }

        // A burst from one frame (several broken entities in one state) counts once.
        var interval = TimeSpan.FromSeconds(_configManager.GetCVar(CVars.NetPvsFullStateRepeatInterval));
        if (now - pvsSession.FullStateRequestCounted < interval)
            return false;

        pvsSession.FullStateRequestCounted = now;
        pvsSession.FullStateRequestRepeats++;

        if (pvsSession.FullStateRequestRepeats <= limit || session.Channel is not { } channel)
            return false;

        Log.Warning($"Client {session} requested a full state from tick {tick} {pvsSession.FullStateRequestRepeats} " +
                    $"times while acking {pvsSession.LastReceivedAck}; disconnecting it so it reconnects.");
        pvsSession.FullStateRequestRepeats = 0;
        channel.Disconnect("Your game stopped applying updates from the server. Please reconnect.");
        return true;
    }

    /// <summary>
    /// The wait once a client has had net.pvs_full_state_limit full states. A stock client asks again after 10 seconds,
    /// so this is a little less: at 10, one that arrives slightly early would have to wait for the one after it.
    /// </summary>
    private static readonly TimeSpan FullStateSlowCooldown = TimeSpan.FromSeconds(9);

    /// <summary>
    /// Counts a full state that is about to be built, whatever tick the client asked from (that number is its own), and
    /// says how long until the next one. A client that gets net.pvs_full_state_limit of them within
    /// net.pvs_full_state_window seconds has to wait longer for the rest of that time. It isn't disconnected: a stock
    /// client asks again each time it can't apply an entity's state, and it would come back to the same entity.
    /// </summary>
    private TimeSpan CountFullState(ICommonSession session, PvsSession pvsSession)
    {
        var limit = _configManager.GetCVar(CVars.NetPvsFullStateLimit);
        if (limit <= 0)
            return FullStateRequestCooldown;

        var now = _gameTiming.RealTime;
        var window = TimeSpan.FromSeconds(_configManager.GetCVar(CVars.NetPvsFullStateWindow));
        if (pvsSession.FullStates == 0 || now - pvsSession.FullStateWindowStart > window)
        {
            pvsSession.FullStateWindowStart = now;
            pvsSession.FullStates = 0;
        }

        pvsSession.FullStates++;
        if (pvsSession.FullStates < limit)
            return FullStateRequestCooldown;

        if (pvsSession.FullStates == limit)
        {
            Log.Warning($"Client {session} requested {limit} full states within {window.TotalSeconds} s; it now gets one " +
                        $"every {FullStateSlowCooldown.TotalSeconds} s at most.");
        }

        return FullStateSlowCooldown;
    }
}
