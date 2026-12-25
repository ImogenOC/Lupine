using System.Numerics;
using Robust.Shared.GameObjects;
using Robust.Shared.Physics.Components;

namespace Robust.Shared.Physics.Systems;

// Wolfgate: a paused entity's body used to stay in AwakeBodies, walked by ClearForces, friction and CollideContacts
// every tick for the whole pause, though island building skips it. Pausing now parks an awake body: it leaves the awake
// set but stays awake, so its velocity, the Awake flag and the sleep and wake events are untouched, and unpausing puts
// it back. Its contacts with other parked or sleeping bodies leave the contact scan meanwhile. Bodies with IgnorePaused
// keep simulating while paused and are never parked.
//
// Lupine: only on the server. A client takes the pause from a game state, which raises no event when it ends, so a body
// parked there could stay out of the awake set.
public abstract partial class SharedPhysicsSystem
{
    /// <summary>See <see cref="CVars.PhysicsSleepPausedBodies"/>.</summary>
    private bool _sleepPausedBodies;

    private void OnPhysicsPaused(EntityUid uid, PhysicsComponent body, ref EntityPausedEvent args)
    {
        if (!_sleepPausedBodies || body.IgnorePaused || !body.Awake || body.WakeOnUnpause)
            return;

        if (AwakeBodies.Remove((uid, body, Transform(uid))))
            body.WakeOnUnpause = true;
    }

    private void OnPhysicsUnpaused(EntityUid uid, PhysicsComponent body, ref EntityUnpausedEvent args)
    {
        if (!body.WakeOnUnpause)
            return;

        // SetAwake clears the flag when something puts a parked body to sleep, so this one is still awake.
        body.WakeOnUnpause = false;

        // ClearForces clears a paused body's force every tick before it can act; drop what built up over the pause.
        if (body.Force != Vector2.Zero)
        {
            body.Force = Vector2.Zero;
            DirtyField(uid, body, nameof(PhysicsComponent.Force));
        }

        if (body.Torque != 0f)
        {
            body.Torque = 0f;
            DirtyField(uid, body, nameof(PhysicsComponent.Torque));
        }

        // OnPhysicsInit can turn CanCollide off without SetAwake; such a body never belonged in the awake set.
        if (!body.CanCollide || body.BodyType == BodyType.Static)
            return;

        AddAwakeBody((uid, body, Transform(uid)));
        WakeContacts(body);
    }
}
