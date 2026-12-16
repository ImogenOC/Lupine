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
}
