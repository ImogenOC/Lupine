using System;
using System.Collections.Concurrent;
using Robust.Shared.GameObjects;

namespace Robust.Server.GameStates;

public sealed partial class PvsOverrideSystem
{
    /// <summary>
    /// Lupine: component types content has opted into shared states; see <see cref="AllowSharedState{T}"/>.
    /// </summary>
    internal readonly ConcurrentDictionary<Type, byte> SharedStateTypes = new();

    /// <summary>
    /// Lupine: with <c>net.pvs_share_states</c> on, lets PVS build a <typeparamref name="T"/> state once per tick and
    /// give the same object to every player who needs it from the same tick, instead of calling the get-state handler
    /// once per player. Only for components whose <see cref="ComponentGetState"/> handler never reads
    /// <see cref="ComponentGetState.Player"/> and that aren't <see cref="IComponent.SessionSpecific"/>; a handler that
    /// shows a player their own view (hands, storage, overlays) must not be opted in. Components with auto-generated
    /// states are shared without this, since the generated handler only reads the from-tick.
    /// </summary>
    public void AllowSharedState<T>() where T : IComponent
    {
        AllowSharedState(typeof(T));
    }

    /// <inheritdoc cref="AllowSharedState{T}"/>
    public void AllowSharedState(Type componentType)
    {
        SharedStateTypes.TryAdd(componentType, 0);
    }
}
