using System;
using System.Collections.Generic;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;
using Robust.Shared.Physics.Components;
using Robust.Shared.Physics.Dynamics;
using Robust.Shared.Physics.Dynamics.Contacts;

namespace Robust.Shared.Physics.Systems;

public abstract partial class SharedPhysicsSystem
{
    /*
     * Lupine: on the server an exception from a collision handler costs its own pair or contact. It used to end the
     * physics step for every map. The client still throws, and its game state code deals with it.
     */

    /// <summary>How long a pair that threw stays out of the log, as a moving one throws every step.</summary>
    private static readonly TimeSpan ContactErrorWindow = TimeSpan.FromMinutes(1);

    /// <summary>Most pairs logged in one window, as a broken handler throws for everything it meets.</summary>
    private const int MaxLoggedContactErrors = 20;

    private readonly HashSet<(EntityUid, EntityUid)> _loggedContactErrors = new();
    private TimeSpan _contactErrorWindowEnd;
    private int _unloggedContactErrors;

    internal bool ContainContactErrors => _netMan.IsServer;

    /// <summary>
    /// Logs an exception thrown while handling a pair of entities, once per pair in each window.
    /// </summary>
    internal void LogContactError(Exception e, EntityUid uidA, EntityUid uidB)
    {
        var now = _gameTiming.RealTime;
        if (now >= _contactErrorWindowEnd)
        {
            var unlogged = _unloggedContactErrors;
            _contactErrorWindowEnd = now + ContactErrorWindow;
            _loggedContactErrors.Clear();
            _unloggedContactErrors = 0;

            if (unlogged > 0)
                Log.Error($"{unlogged} more collision exceptions were not logged.");
        }

        var pair = uidA.Id < uidB.Id ? (uidA, uidB) : (uidB, uidA);
        if (_loggedContactErrors.Count >= MaxLoggedContactErrors || !_loggedContactErrors.Add(pair))
        {
            _unloggedContactErrors++;
            return;
        }

        Log.Log(LogLevel.Error, e, $"Caught exception while colliding {ToPrettyString(uidA)} with {ToPrettyString(uidB)}.");
    }

    /// <summary>
    /// Raises a contact's event on one of its entities. If a handler throws, the other entity still gets its event.
    /// </summary>
    private void RaiseContactEvent<T>(EntityUid uid, EntityUid other, ref T ev, bool broadcast = false) where T : notnull
    {
        try
        {
            RaiseLocalEvent(uid, ref ev, broadcast);
        }
        catch (Exception e) when (ContainContactErrors)
        {
            LogContactError(e, uid, other);
        }
    }

    /// <summary>
    /// Wakes a body because one of its contacts changed.
    /// </summary>
    private void WakeContactBody(EntityUid uid, PhysicsComponent body, EntityUid other)
    {
        try
        {
            SetAwake((uid, body), true);
        }
        catch (Exception e) when (ContainContactErrors)
        {
            LogContactError(e, uid, other);
        }
    }

    /// <summary>
    /// <see cref="AddPair(Entity{PhysicsComponent,TransformComponent},Entity{PhysicsComponent,TransformComponent},string,string,Fixture,int,Fixture,int,PhysicsComponent,PhysicsComponent,ContactFlags)"/>
    /// for two grids. If a handler throws, the pair doesn't collide.
    /// </summary>
    internal void AddGridPair(
        Entity<PhysicsComponent, TransformComponent> entA, Entity<PhysicsComponent, TransformComponent> entB,
        string fixtureAId, string fixtureBId,
        Fixture fixtureA, int indexA,
        Fixture fixtureB, int indexB,
        PhysicsComponent bodyA, PhysicsComponent bodyB)
    {
        try
        {
            AddPair(entA, entB, fixtureAId, fixtureBId, fixtureA, indexA, fixtureB, indexB, bodyA, bodyB, ContactFlags.Grid);
        }
        catch (Exception e) when (ContainContactErrors)
        {
            LogContactError(e, entA.Owner, entB.Owner);
        }
    }

    /// <summary>
    /// Destroys the contact the scan was on when it threw, so the pair doesn't collide.
    /// </summary>
    private void DropScannedContact(Exception e)
    {
        // The awake list is in Seq order. The contact is right behind the cursor, unless a handler already destroyed it.
        var node = _scanNext == null ? _activeContacts.Last : _scanNext.Previous;
        while (node != null && node.Value.Seq > _scanSeq)
        {
            node = node.Previous;
        }

        if (node == null || node.Value.Seq != _scanSeq)
        {
            LogContactError(e, EntityUid.Invalid, EntityUid.Invalid);
            return;
        }

        var contact = node.Value;
        LogContactError(e, contact.EntityA, contact.EntityB);
        DestroyContact(contact);
    }
}
