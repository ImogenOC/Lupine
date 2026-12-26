using System.Collections.Generic;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Map.Components;
using Robust.Shared.Timing;

namespace Robust.Server.GameStates;

// Lupine: force-sent entities ignore the PVS budgets, and every grid is one. Someone who joined, asked for a full state or
// entered another solar system got thousands of grids, with all their tiles, in a single state. That state took longer
// than the rest of the tick, and the tick waits for the last session. A grid the client doesn't have yet now counts
// against net.pvs_forced_budget, and those over it follow in the next states.
//
// Only grids can wait, and only if nothing force-sent or overridden is attached to them: the client must have what an
// entity is attached to. What a viewer is attached to is added on its own, and a grid in view goes with its first chunk.
internal sealed partial class PvsSystem
{
    [Dependency] private EntityQuery<MapGridComponent> _gridQuery = default!;

    private int _forcedBudget;
    private int _clientBudgetMax;

    /// <summary>What force-sent entities other than grids, and global overrides, are attached to.</summary>
    private readonly HashSet<EntityUid> _forcedParents = new();

    private void CacheForcedGrids()
    {
        _forcedParents.Clear();
        _forcedParents.UnionWith(_globalOverrideSet);

        foreach (var uid in _pvsOverride.ForceSend)
        {
            if (_gridQuery.HasComp(uid))
                continue;

            var parent = uid;
            while (parent.IsValid() && _forcedParents.Add(parent))
            {
                parent = _xformQuery.GetComponent(parent).ParentUid;
            }
        }
    }

    /// <summary>
    /// Adds an entity of the force-send list, unless it is a grid that is new to the client and has to wait.
    /// </summary>
    private void AddForcedEntity(PvsSession session, ref PvsChunk.ChunkEntity ent, GameTick fromTick)
    {
        ref var meta = ref _metadataMemory.GetRef(ent.Ptr.Index);
        meta.Validate(ent.Meta);

        if (!IsNewForcedGrid(session, ent.Uid, ent.Ptr, out var grid))
        {
            AddEntity(session, ref ent, ref meta, fromTick);
            return;
        }

        if (session.ForcedBudget <= 0)
            return;

        var budget = session.Budget;
        AddEntity(session, ref ent, ref meta, fromTick);
        SpendForcedBudget(session, grid!, budget);
    }

    /// <summary>
    /// Adds an entity of the session's own force-send list and what it is attached to, unless it is a grid that is new to
    /// the client and has to wait.
    /// </summary>
    private void AddSessionForcedEntity(PvsSession session, EntityUid uid, GameTick fromTick, int mask)
    {
        if (!_metaQuery.TryGetComponent(uid, out var meta)
            || meta.PvsData == PvsIndex.Invalid
            || !IsNewForcedGrid(session, uid, meta.PvsData, out var grid))
        {
            RecursivelyAddOverride(session, uid, fromTick, addChildren: false, mask);
            return;
        }

        if (session.ForcedBudget <= 0)
            return;

        var budget = session.Budget;
        RecursivelyAddOverride(session, uid, fromTick, addChildren: false, mask);
        SpendForcedBudget(session, grid!, budget);
    }

    private bool IsNewForcedGrid(PvsSession session, EntityUid uid, PvsIndex index, out MapGridComponent? grid)
    {
        grid = null;
        if (_forcedBudget <= 0)
            return false;

        // One sent last tick and not acked yet is sent again.
        ref var data = ref session.DataMemory.GetRef(index.Index);
        if (data.EntityLastAcked != GameTick.Zero || data.LastSeen + 1 >= _gameTiming.CurTick)
            return false;

        return _gridQuery.TryGetComponent(uid, out grid)
               && !_forcedParents.Contains(uid)
               && _xformQuery.GetComponent(uid).ParentUid.IsValid(); // A map's own grid
    }

    /// <param name="before">The other budgets before the grid was added. It doesn't count against those, or there would be
    /// nothing left for what the client can see.</param>
    private static void SpendForcedBudget(PvsSession session, MapGridComponent grid, PvsBudget before)
    {
        session.ForcedBudget -= 1 + grid.Chunks.Count;
        session.Budget.NewCount = before.NewCount;
        session.Budget.EnterCount = before.EnterCount;
        session.Budget.EnteringSent = before.EnteringSent;
    }
}