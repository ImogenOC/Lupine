using System;
using Robust.Shared.Analyzers;
using Robust.Shared.GameObjects;
using Robust.Shared.Player;

namespace Robust.Server.ViewVariables;

/// <summary>
///     Lupine: tells server content what was changed through View Variables.
/// </summary>
[NotContentImplementable]
public interface IServerViewVariablesManager
{
    /// <summary>
    ///     Raised on the game thread after a value was written, or a path invoked, through View Variables on the server.
    /// </summary>
    /// <remarks>
    ///     The change is made and the client has its answer by then. An exception from a listener is logged and goes no
    ///     further. A write that was refused or left the value as it was is not reported.
    /// </remarks>
    event Action<ViewVariablesChange>? Changed;
}

/// <summary>
///     One change made through View Variables. Texts are cut to <see cref="MaxTextLength"/> characters.
/// </summary>
/// <param name="Player">Who made it, or null for the server console and server code.</param>
/// <param name="Kind">Whether a value was written or a path invoked.</param>
/// <param name="Path">What was written or invoked, such as <c>/entity/12/MetaData/EntityName</c>.</param>
/// <param name="Entity">The entity the path starts at, as it was before the change. Null if it starts elsewhere.</param>
/// <param name="OldValue">The value before. Null if it could not be read, and for an invocation.</param>
/// <param name="NewValue">The value after, or the one given if it can't be read. For an invocation, its arguments.</param>
public sealed record ViewVariablesChange(
    ICommonSession? Player,
    ViewVariablesChangeKind Kind,
    string Path,
    EntityStringRepresentation? Entity,
    string? OldValue,
    string NewValue)
{
    public const int MaxTextLength = 256;
}

public enum ViewVariablesChangeKind : byte
{
    Write,
    Invoke,
}
