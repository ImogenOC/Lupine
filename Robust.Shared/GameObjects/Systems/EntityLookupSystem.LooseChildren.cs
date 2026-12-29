using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Numerics;
using Robust.Shared.Maths;
using Robust.Shared.Physics;
using Robust.Shared.Utility;

namespace Robust.Shared.GameObjects;

// Lupine: moving something moves its children in the lookup trees as well, except for those in its containers, which are in
// no tree. A dressed person has dozens of children, organs, clothes and what they hold, and hardly ever one that is loose.
// Every step went through all of them to find that out.
//
// TransformComponent.LooseChildren keeps the loose ones once they were looked up. A child can only become loose in two ways,
// and both reset it: it is added to the children (TransformComponent.AddChild, the only way in), or its InContainer flag is
// cleared (SharedContainerSystem.Remove and MetaDataSystem.RemoveFlag, the only places that do). One that leaves resets it
// too. One that is put in a container without changing parents doesn't, so that is still checked for the few in the list.
public sealed partial class EntityLookupSystem
{
    /// <summary>See <see cref="CVars.LookupSkipContained"/>. Never on for a client.</summary>
    private bool _skipContained;

    private readonly List<EntityUid> _looseScratch = new();

    /// <summary>
    /// Updates the children of an entity with containers, as the loop over all of them in
    /// <see cref="AddOrUpdateEntityTreeDown(EntityUid, BroadphaseComponent, TransformComponent, EntityUid, TransformComponent, Vector2, Angle, bool)"/>
    /// does, and in the same order.
    /// </summary>
    private void AddOrUpdateLooseChildren(
        EntityUid broadUid,
        BroadphaseComponent broadphase,
        TransformComponent broadphaseXform,
        EntityUid uid,
        TransformComponent xform,
        Vector2 worldPos,
        Angle worldRot)
    {
        foreach (var child in GetLooseChildren(uid, xform))
        {
            // It may have been put in a container since.
            if ((_metaQuery.GetComponent(child).Flags & MetaDataFlags.InContainer) != 0x0)
                continue;

            var childXform = _xformQuery.GetComponent(child);
            AddOrUpdateEntityTreeDown(
                broadUid,
                broadphase,
                broadphaseXform,
                child,
                childXform,
                worldRot.RotateVec(childXform.LocalPosition) + worldPos,
                worldRot + childXform.LocalRotation,
                recursive: true);
        }
    }

    /// <summary>
    /// At least the children that are in no container. The array is never changed, so it can be gone through while
    /// children come and go.
    /// </summary>
    private EntityUid[] GetLooseChildren(EntityUid uid, TransformComponent xform)
    {
        if (xform.LooseChildren is { } known)
        {
            AssertLooseChildren(uid, xform, known);
            return known;
        }

        _looseScratch.Clear();
        foreach (var child in xform._children)
        {
            if ((_metaQuery.GetComponent(child).Flags & MetaDataFlags.InContainer) == 0x0)
                _looseScratch.Add(child);
        }

        var loose = _looseScratch.Count == 0 ? Array.Empty<EntityUid>() : _looseScratch.ToArray();
        xform.LooseChildren = loose;
        return loose;
    }

    /// <summary>Compares the known loose children with all of them.</summary>
    [Conditional("DEBUG")]
    private void AssertLooseChildren(EntityUid uid, TransformComponent xform, EntityUid[] loose)
    {
        foreach (var child in xform._children)
        {
            if ((_metaQuery.GetComponent(child).Flags & MetaDataFlags.InContainer) != 0x0)
                continue;

            DebugTools.Assert(Array.IndexOf(loose, child) >= 0,
                $"{ToPrettyString(child)} is loose on {ToPrettyString(uid)}, and the lookup doesn't know");
        }

        foreach (var child in loose)
        {
            DebugTools.Assert(xform._children.Contains(child),
                $"{ToPrettyString(child)} has left {ToPrettyString(uid)}, and the lookup doesn't know");
        }
    }
}
