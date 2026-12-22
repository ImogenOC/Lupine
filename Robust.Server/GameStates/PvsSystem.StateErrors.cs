using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Log;
using Robust.Shared.Player;
using Robust.Shared.Threading;
using Robust.Shared.Timing;
using Robust.Shared.Utility;

namespace Robust.Server.GameStates;

// Lupine: what happens when a player's state can't be built.
//
// - A component whose get-state handler throws is left out of the entity's state. The client keeps what it had until
//   the component changes again. It is logged once per component type, as everyone in view asks for it every tick.
//   The try blocks sit in their own methods, called only for a component that has a state to build.
// - When the rest of a session's state fails, that tick is treated like a lost packet: the client gets no state and is
//   told of nothing leaving its view. What did leave is worked out against the last state that was built, next time.
internal sealed partial class PvsSystem
{
    /// <summary>Component types whose state has failed and been logged.</summary>
    private readonly ConcurrentDictionary<Type, byte> _failedStateTypes = new();

    /// <summary>
    /// Gets a component's state for a player or a replay. False if a handler threw.
    /// </summary>
    private bool TryBuildState(
        EntityUid uid,
        IComponent component,
        ushort netId,
        GameTick fromTick,
        ICommonSession? player,
        ref ComponentGetState stateEv,
        out IComponentState? state,
        out bool excludeReplays)
    {
        excludeReplays = false;

        try
        {
            if (player != null && _shareStates)
                state = GetSharedState(uid, component, netId, fromTick, player, ref stateEv);
            else
                state = BuildState(uid, component, netId, fromTick, player, ref stateEv, out excludeReplays);

            return true;
        }
        catch (Exception e)
        {
            LogStateError(e, uid, component);
            state = null;
            return false;
        }
    }

    /// <summary>
    /// Gets a component's state for a client that asked for everything. False if a handler threw.
    /// </summary>
    private bool TryGetFullState(
        EntityUid uid,
        IComponent component,
        ushort netId,
        ref ComponentGetState stateEv,
        out IComponentState? state)
    {
        try
        {
            state = ComponentState(uid, component, netId, ref stateEv, out _);
            return true;
        }
        catch (Exception e)
        {
            LogStateError(e, uid, component);
            state = null;
            return false;
        }
    }

    /// <summary>
    /// Whether a player may have a session-specific component's state. Null if a handler threw.
    /// </summary>
    private bool? CanGetState(EntityUid uid, IComponent component, ICommonSession player)
    {
        try
        {
            return EntityManager.CanGetComponentState(component, player);
        }
        catch (Exception e)
        {
            LogStateError(e, uid, component);
            return null;
        }
    }

    private void LogStateError(Exception e, EntityUid uid, IComponent component)
    {
        var type = component.GetType();
        if (_failedStateTypes.TryAdd(type, 0))
            Log.Log(LogLevel.Error, e, $"Caught exception while getting the state of {type.Name} on {ToPrettyString(uid)}. It is left out of game states. Not logged again for this component.");
    }

    /// <summary>
    /// The entities a session was last sent, to work out which have left its view: last tick's, or those from before
    /// its state started failing. False if that was too long ago, as PVS indices are reused in time.
    /// </summary>
    private bool TryGetLeaveList(PvsSession session, [NotNullWhen(true)] out List<PvsIndex>? list)
    {
        var tick = session.LeaveFrom == GameTick.Zero ? _gameTiming.CurTick - 1 : session.LeaveFrom;
        list = null;
        return tick + DirtyBufferSize >= _gameTiming.CurTick && session.PreviouslySent.TryGetValue(tick, out list);
    }

    /// <summary>
    /// Cleans up after a session whose state could not be built or serialised.
    /// </summary>
    private void OnSessionStateFailed(PvsSession session)
    {
        // Compare with the same list again next time, instead of with this tick's half-built one.
        if (session.LeaveFrom == GameTick.Zero)
            session.LeaveFrom = _gameTiming.CurTick - 1;

        // The leave job would report everything the build hadn't reached yet.
        session.LastSent = null;

        // What the client holds counts as sent. Otherwise all of it enters view again next tick, and what is over the
        // budget for that is reported as gone.
        if (TryGetLeaveList(session, out var held))
        {
            foreach (var index in CollectionsMarshal.AsSpan(held))
            {
                ref var data = ref session.DataMemory.GetRef(index.Index);
                if (data.LastSeen != GameTick.Zero)
                    data.LastSeen = _gameTiming.CurTick;
            }
        }

        if (session.ToSend != null)
        {
            _entDataListPool.Return(session.ToSend);
            session.ToSend = null;
        }

        // May hold half a state.
        session.StateStream?.Dispose();
        session.StateStream = null;

        ClearSessionState(session);

        // The client still needs the deletions since its last ack.
        InterlockedHelper.Min(ref _oldestAck, session.FromTick.Value);
    }
}
