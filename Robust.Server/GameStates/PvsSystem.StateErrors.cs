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
// - A component whose get-state handler throws is left out of the entity's state, and the client keeps what it had. The
//   client acks that state, so nothing would send it the missed change again. The component is therefore sent whole to
//   everyone from the next tick on, and again after a growing wait while it keeps failing (RetryFailedStates). It is
//   logged once per component type. The try blocks sit in their own methods, called only for a component that has a
//   state to build.
// - When the rest of a session's state fails, that tick is treated like a lost packet: the client gets no state and is
//   told of nothing leaving its view. What did leave is worked out against the last state that was built, next time.
//   After DirtyBufferSize ticks that list is too old to use, so the session gets a full state, which drops what it no
//   longer sees (ResyncFailedSessions). From then on it no longer keeps the deletion history from being culled.
internal sealed partial class PvsSystem
{
    /// <summary>
    /// Longest wait before a component that keeps failing is tried again, or a session gets another full state.
    /// </summary>
    private const uint MaxStateRetryTicks = 300;

    /// <summary>First wait between two full states for a session that keeps failing.</summary>
    private const uint MinResyncWait = DirtyBufferSize * 2;

    /// <summary>Most sessions <see cref="ResyncFailedSessions"/> resets in a tick.</summary>
    private const int MaxResyncsPerTick = 4;

    /// <summary>Component types whose state has failed and been logged.</summary>
    private readonly ConcurrentDictionary<Type, byte> _failedStateTypes = new();

    /// <summary>Components whose state failed since <see cref="RetryFailedStates"/> last ran.</summary>
    private readonly ConcurrentDictionary<IComponent, EntityUid> _failedStates = new();

    private readonly Dictionary<IComponent, StateRetry> _stateRetries = new();

    private sealed class StateRetry(EntityUid uid, GameTick due)
    {
        public readonly EntityUid Uid = uid;
        public GameTick Due = due;
        public uint Wait = 1;

        /// <summary>False once it was tried, until it fails again.</summary>
        public bool Waiting = true;
    }

    /// <summary>
    /// Marks components whose state failed as new, so that everyone gets their full state. A player who missed a change
    /// has acked a later tick, and a delta from there leaves it out. Runs on the main thread before states are built.
    /// </summary>
    private void RetryFailedStates()
    {
        if (_stateRetries.Count == 0 && _failedStates.IsEmpty)
            return;

        var curTick = _gameTiming.CurTick;
        foreach (var (component, uid) in _failedStates)
        {
            if (!_stateRetries.TryGetValue(component, out var retry))
            {
                _stateRetries.Add(component, new StateRetry(uid, curTick));
            }
            else if (!retry.Waiting)
            {
                retry.Wait = Math.Min(retry.Wait * 2, MaxStateRetryTicks);
                retry.Due = curTick + retry.Wait;
                retry.Waiting = true;
            }
        }

        _failedStates.Clear();

        foreach (var (component, retry) in _stateRetries)
        {
            // Gone, or it has not failed for a while since it was tried. Not sooner: if only deltas fail, the full state
            // works and the next failure comes a few ticks later.
            if (component.Deleted || !retry.Waiting && curTick > retry.Due + MaxStateRetryTicks)
            {
                _stateRetries.Remove(component);
                continue;
            }

            if (!retry.Waiting || curTick < retry.Due)
                continue;

            retry.Waiting = false;
            component.CreationTick = curTick;
            Dirty(retry.Uid, component);
        }
    }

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
            OnStateFailed(e, uid, component);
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
            OnStateFailed(e, uid, component);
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
            OnStateFailed(e, uid, component);
            return null;
        }
    }

    private void OnStateFailed(Exception e, EntityUid uid, IComponent component)
    {
        _failedStates.TryAdd(component, uid);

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
        return !IsLeaveListLost(session) && session.PreviouslySent.TryGetValue(tick, out list);
    }

    /// <summary>
    /// Whether a session's state has failed for so long that what left its view since can't be worked out. The history
    /// always holds more than this many ticks, so the list isn't pushed out while it is in use.
    /// </summary>
    private bool IsLeaveListLost(PvsSession session)
    {
        return session.LeaveFrom != GameTick.Zero && session.LeaveFrom + DirtyBufferSize <= _gameTiming.CurTick;
    }

    /// <summary>
    /// Gives sessions whose state failed for too long a full state next. Clearing a session's data takes a while, so only
    /// a few are done in a tick. When only full states work, a session is back here every DirtyBufferSize ticks, so the
    /// wait for the next one doubles. Runs on the main thread before states are built.
    /// </summary>
    private void ResyncFailedSessions()
    {
        var curTick = _gameTiming.CurTick;
        var left = MaxResyncsPerTick;
        foreach (var session in _sessions)
        {
            if (session.RequestedFull || !IsLeaveListLost(session) || curTick < session.NextResync)
                continue;

            session.ResyncWait = curTick > session.NextResync + MaxStateRetryTicks
                ? MinResyncWait
                : Math.Clamp(session.ResyncWait * 2, MinResyncWait, MaxStateRetryTicks);
            session.NextResync = curTick + session.ResyncWait;

            Log.Warning($"The game state of {session.Session} failed for {curTick.Value - session.LeaveFrom.Value} ticks; sending a full state next.");
            ForceFullState(session);
            if (--left == 0)
                return;
        }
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

        // Grids that dropped out of the force-send list this tick are only sent now, for the leave job to see them. The
        // session's own list is kept as well.
        if (_forceDelta)
        {
            foreach (var ent in _forceDropped)
            {
                session.ForceDropped.Add(ent.Owner);
            }
        }

        // May hold half a state.
        session.StateStream?.Dispose();
        session.StateStream = null;

        ClearSessionState(session);

        // A full state is next, so none of the deletions until now are needed. Nothing else trims these while it fails.
        if (session.RequestedFull)
            session.DeletionHistory.Clear();

        // The client got nothing to ack, so this tick doesn't count against it; see PvsSystem.AckGuard.cs.
        session.AckWaitStart++;

        // The client still needs the deletions since its last ack, unless it is due a full state.
        if (!session.RequestedFull && !IsLeaveListLost(session))
            InterlockedHelper.Min(ref _oldestAck, GetOldestNeeded(session));
    }
}
