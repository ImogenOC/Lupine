using System;
using Robust.Shared.GameObjects;
using Robust.Shared.Network;
using Robust.Shared.Player;
using Robust.Shared.Reflection;
using Robust.Shared.Utility;
using Robust.Shared.ViewVariables;

namespace Robust.Server.ViewVariables;

internal sealed partial class ServerViewVariablesManager
{
    private const string EntityPathPrefix = "entity/";

    public event Action<ViewVariablesChange>? Changed;

    protected override Action<object?>? BeforePathWrite(INetChannel? user, string path, ViewVariablesPath target)
    {
        return Changed != null && target.CanSet
            ? BeforeWrite(user, path, target.Read)
            : null;
    }

    protected override Action? BeforePathInvoke(INetChannel? user, string path, ViewVariablesPath target, string arguments)
    {
        if (Changed == null || !target.CanInvoke)
            return null;

        var entity = GetPathEntity(path);
        return () => RaiseChanged(user, ViewVariablesChangeKind.Invoke, path, entity, null, arguments);
    }

    /// <summary>
    ///     As <see cref="BeforePathWrite"/>, for a member in a session's window.
    /// </summary>
    private Action<object?>? BeforeWindowWrite(INetChannel user, ViewVariablesSession session, object[] propertyIndex)
    {
        if (Changed == null || session.GetMember(propertyIndex) is not {} member)
            return null;

        return BeforeWrite(user, $"{session.Path}/{member.Name}", () => member.GetValue(session.Object));
    }

    /// <summary>
    ///     Reads the old value, and returns what reports the change once it is made.
    /// </summary>
    private Action<object?> BeforeWrite(INetChannel? user, string path, Func<object?> read)
    {
        var entity = GetPathEntity(path);
        var (wasRead, oldValue, oldText) = Read(read);

        return given =>
        {
            var (isRead, newValue, newText) = Read(read);
            if (wasRead && isRead && IsSame(oldValue, newValue))
                return;

            RaiseChanged(user, ViewVariablesChangeKind.Write, path, entity, oldText, newText ?? Describe(given));
        };
    }

    private void RaiseChanged(
        INetChannel? user,
        ViewVariablesChangeKind kind,
        string path,
        EntityStringRepresentation? entity,
        string? oldValue,
        string newValue)
    {
        if (Changed is not {} changed)
            return;

        ICommonSession? player = null;
        if (user != null)
            _playerManager.TryGetSessionByChannel(user, out player);

        var change = new ViewVariablesChange(player, kind, Shorten(path), entity, oldValue, Shorten(newValue));
        foreach (var listener in Delegate.EnumerateInvocationList(changed))
        {
            try
            {
                listener(change);
            }
            catch (Exception e)
            {
                Sawmill.Error($"Exception in a listener for View Variables changes: {e}");
            }
        }
    }

    private EntityStringRepresentation? GetPathEntity(string path)
    {
        var relative = path.AsSpan().TrimStart('/');
        if (!relative.StartsWith(EntityPathPrefix))
            return null;

        relative = relative[EntityPathPrefix.Length..];
        var end = relative.IndexOf('/');
        if (!int.TryParse(end < 0 ? relative : relative[..end], out var id))
            return null;

        return _entityManager.ToPrettyString(new EntityUid(id));
    }

    private static (bool Read, object? Value, string? Text) Read(Func<object?> read)
    {
        try
        {
            var value = read();
            return (true, value, Describe(value));
        }
        catch (Exception)
        {
            return (false, null, null);
        }
    }

    /// <summary>
    ///     The text the window shows for a value.
    /// </summary>
    private static string Describe(object? value)
    {
        try
        {
            return Shorten(PrettyPrint.PrintUserFacing(value) ?? string.Empty);
        }
        catch (Exception)
        {
            return value?.GetType().Name ?? "null";
        }
    }

    private static string Shorten(string text)
    {
        if (text.Length <= ViewVariablesChange.MaxTextLength)
            return text;

        const string ellipsis = "...";
        var length = ViewVariablesChange.MaxTextLength - ellipsis.Length;

        // Don't cut a surrogate pair in half.
        if (char.IsHighSurrogate(text[length - 1]))
            length--;

        return text[..length] + ellipsis;
    }

    private static bool IsSame(object? oldValue, object? newValue)
    {
        if (oldValue is not (ValueType or string))
            return ReferenceEquals(oldValue, newValue);

        try
        {
            return oldValue.Equals(newValue);
        }
        catch (Exception)
        {
            return false;
        }
    }
}
