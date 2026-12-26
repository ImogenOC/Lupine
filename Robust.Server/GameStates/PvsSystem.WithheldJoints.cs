using System.Collections.Generic;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Physics;
using Robust.Shared.Physics.Dynamics.Joints;
using Robust.Shared.Timing;

namespace Robust.Server.GameStates;

// Lupine: a client that gets a grid with a joint to one it doesn't have makes the joint with an invalid other end. When
// that grid comes later it can't repair it: a state for a joint the client already has never changes its ends. That
// happened to docked ships of which one was known before, through a shield or anything else that is overridden and sits
// on it. Sending the other ship along would send whatever is docked to that one as well, to every player.
//
// Joints to grids the client doesn't have are left out instead. When the other grid arrives, the client makes the joint
// for both as it initialises it. The first grid's joints are then sent once more, as what the client was last told about
// them has to be right as well: it goes back to that when it resets a prediction.
internal sealed partial class PvsSystem
{
    /// <summary>Grids whose joints are sent again next tick. Session threads add to it under a lock.</summary>
    private readonly HashSet<EntityUid> _jointsToResend = new();

    private ushort? _jointNetId;

    private void InitializeWithheldJoints()
    {
        _jointNetId = EntityManager.ComponentFactory.GetRegistration<JointComponent>().NetID;
    }

    /// <summary>Runs on the main thread before states are built.</summary>
    private void ResendJoints()
    {
        foreach (var uid in _jointsToResend)
        {
            if (_jointQuery.TryGetComponent(uid, out var joints))
                Dirty(uid, joints);
        }

        _jointsToResend.Clear();
    }

    /// <summary>
    /// Takes joints to grids that the client doesn't have out of the state being built, once everything is in it, and
    /// notes the grids whose joints can be sent now that the other one has come.
    /// </summary>
    private void WithholdJoints(PvsSession session)
    {
        foreach (var state in session.States)
        {
            if (state.ComponentChanges.Value is not List<ComponentChange> changes)
                continue;

            for (var i = 0; i < changes.Count; i++)
            {
                var change = changes[i];
                if (change.NetID != _jointNetId)
                    continue;

                if (change.State is JointComponentState joints && WithholdJoints(session, state.NetEntity, joints) is { } reduced)
                    changes[i] = new ComponentChange(change.NetID, reduced, change.LastModifiedTick);

                break;
            }
        }

        if (session.WithheldJoints.Count == 0)
            return;

        foreach (var pair in session.WithheldJoints)
        {
            var (grid, other) = pair;
            if (!TryGetGridData(session, other, out var otherData) || !TryGetGridData(session, grid, out var data)
                || data.LastSeen == GameTick.Zero)
            {
                session.WithheldJoints.Remove(pair);
                continue;
            }

            if (otherData.LastSeen == GameTick.Zero)
                continue;

            session.WithheldJoints.Remove(pair);
            if (!TryGetEntity(grid, out var uid))
                continue;

            lock (_jointsToResend)
            {
                _jointsToResend.Add(uid.Value);
            }
        }
    }

    /// <summary>
    /// A copy without the joints to grids the client doesn't have, or null if there are none. The original may be shared
    /// with other sessions.
    /// </summary>
    private JointComponentState? WithholdJoints(PvsSession session, NetEntity grid, JointComponentState state)
    {
        Dictionary<string, JointState>? kept = null;
        foreach (var (id, joint) in state.Joints)
        {
            var other = joint.UidA == grid ? joint.UidB : joint.UidA;
            if (!TryGetGridData(session, other, out var data) || data.LastSeen != GameTick.Zero)
                continue;

            // Only between grids. The other end of any other joint comes and goes as the client's view does.
            if (kept == null)
            {
                if (!TryGetGridData(session, grid, out _))
                    return null;

                kept = new Dictionary<string, JointState>(state.Joints);
            }

            kept.Remove(id);
            session.WithheldJoints.Add((grid, other));
        }

        return kept == null ? null : new JointComponentState(state.Relay, kept);
    }

    /// <summary>What a session has been sent of an entity, if that is a grid.</summary>
    private bool TryGetGridData(PvsSession session, NetEntity entity, out PvsData data)
    {
        if (!TryGetEntityData(entity, out var uid, out var meta)
            || meta.PvsData == PvsIndex.Invalid
            || meta.EntityLifeStage >= EntityLifeStage.Terminating
            || !_gridQuery.HasComp(uid.Value))
        {
            data = default;
            return false;
        }

        data = session.DataMemory.GetRef(meta.PvsData.Index);
        return true;
    }
}