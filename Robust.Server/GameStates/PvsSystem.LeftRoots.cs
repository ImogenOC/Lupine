using System;
using System.Collections.Generic;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Timing;

namespace Robust.Server.GameStates;

// Lupine: a range-limited grid or map that left a client's view was deleted there on the next tick, with everything on it,
// and sent whole again to a player who came back. Someone who goes back and forth had a map's grids deleted and sent anew
// on every trip, and the client went through all of that. The client now keeps such a root for net.pvs_root_linger. It
// isn't told anything about it, so a player who is back in time only gets what changed. The entities on it leave view one
// by one as always.
internal sealed partial class PvsSystem
{
    private uint _rootLingerTicks;

    /// <summary>
    /// Evicts the roots that left the client's view long enough ago, unless it needs them again. Runs on the session's own
    /// thread before its state is built, once its viewers and visible chunks are known.
    /// </summary>
    private void EvictLeftRoots(PvsSession session)
    {
        var cur = _gameTiming.CurTick;
        var needed = session.NeededRoots;
        needed.Clear();

        for (var left = session.LeftRoots.Count; left > 0; left--)
        {
            var (root, leftTick) = session.LeftRoots.Peek();
            if (leftTick + _rootLingerTicks >= cur)
                break;

            session.LeftRoots.Dequeue();

            // One that is deleted on the server is in the session's deletion history.
            if (!TryGetEntityData(root, out var uid, out var meta)
                || meta.EntityLifeStage >= EntityLifeStage.Terminating
                || meta.PvsData == PvsIndex.Invalid
                || !_rangeLimitedRoots.Contains(meta.PvsData))
            {
                continue;
            }

            // Back in view since, and in the queue again if it left once more. Or evicted along with another root.
            ref var data = ref session.DataMemory.GetRef(meta.PvsData.Index);
            if (data.LastSeen == GameTick.Zero || data.LastSeen > leftTick)
                continue;

            if (needed.Count == 0)
                GetNeededRoots(session, needed);

            // It is sent in this state, and dropped here the next time, or held up by a budget and looked at again.
            if (needed.Contains(uid.Value))
            {
                session.LeftRoots.Enqueue((root, cur - 1));
                continue;
            }

            session.Evicted.Add((root, cur));
            session.EvictedRoots.Add(root);
            data = new PvsData { Evicted = cur };
        }

        EvictRootDescendants(session);
    }

    /// <summary>Collects the grids and maps that something in the state about to be built is on or attached to.</summary>
    private void GetNeededRoots(PvsSession session, HashSet<EntityUid> needed)
    {
        foreach (var viewer in session.Viewers)
        {
            AddWithParents(viewer.Owner, needed);
        }

        foreach (var chunk in session.ChunkSet)
        {
            needed.Add(chunk.Root.Owner);
            needed.Add(chunk.Map.Owner);
        }

        needed.UnionWith(_forceOverrideSet);
        needed.UnionWith(_globalOverrideSet);

        if (_pvsOverride.SessionForceSend.TryGetValue(session.Session, out var force))
        {
            foreach (var uid in force)
            {
                AddWithParents(uid, needed);
            }
        }

        if (!_pvsOverride.SessionOverrides.TryGetValue(session.Session, out var overrides))
            return;

        foreach (var uid in overrides)
        {
            AddWithParents(uid, needed);
        }
    }

    private void AddWithParents(EntityUid uid, HashSet<EntityUid> set)
    {
        while (uid.IsValid() && set.Add(uid) && _xformQuery.TryGetComponent(uid, out var xform))
        {
            uid = xform.ParentUid;
        }
    }

    /// <summary>
    /// The tick up to which this client's next state may need the history of deletions. A root it keeps gets what changed
    /// since the client last acked it, which is older than the client's last ack.
    /// </summary>
    private uint GetOldestNeeded(PvsSession session)
    {
        var oldest = session.FromTick.Value;
        foreach (var (root, _) in session.LeftRoots)
        {
            if (!TryGetEntityData(root, out _, out var meta) || meta.PvsData == PvsIndex.Invalid)
                continue;

            var acked = session.DataMemory.GetRef(meta.PvsData.Index).EntityLastAcked;
            if (acked != GameTick.Zero)
                oldest = Math.Min(oldest, acked.Value);
        }

        return oldest;
    }
}