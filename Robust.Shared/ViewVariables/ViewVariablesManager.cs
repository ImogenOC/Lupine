using System;
using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Log;
using Robust.Shared.Network;
using Robust.Shared.Prototypes;
using Robust.Shared.Reflection;
using Robust.Shared.Serialization.Manager;
using Robust.Shared.Utility;

namespace Robust.Shared.ViewVariables;

internal abstract partial class ViewVariablesManager : IViewVariablesManager, IPostInjectInit
{
    [Dependency] private ISerializationManager _serMan = default!;
    [Dependency] private IEntityManager _entMan = default!;
    [Dependency] private IComponentFactory _compFact = default!;
    [Dependency] private IPrototypeManager _protoMan = default!;
    [Dependency] private IReflectionManager _reflectionMan = default!;
    [Dependency] private INetManager _netMan = default!;
    [Dependency] private ILogManager _logMan = default!;

    private readonly Dictionary<Type, HashSet<object>> _cachedTraits = new();

    private const BindingFlags MembersBindings =
        BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic;

    protected ISawmill Sawmill = default!;

    public virtual void Initialize()
    {
        InitializeDomains();
        InitializeTypeHandlers();
        InitializeRemote();
    }

    public object? ReadPath(string path)
    {
        return ResolvePath(path)?.Get();
    }

    public string? ReadPathSerialized(string path)
    {
        if (ResolvePath(path) is not {} p)
            return null;

        var obj = p.Get();

        if (obj == null)
            return "null";

        // This will throw if the object cannot be serialized, resort to ToString if so.
        try
        {
            return SerializeValue(p.Type, obj);
        }
        catch (Exception)
        {
            return obj.ToString();
        }
    }

    public void WritePath(string path, string value)
    {
        WritePath(path, value, null);
    }

    /// <summary>
    ///     Lupine: <see cref="WritePath(string,string)"/> on behalf of a client, or of nobody if null.
    /// </summary>
    internal void WritePath(string path, string value, INetChannel? user)
    {
        if (ResolvePath(path) is not {} resPath)
            return;

        var newValue = DeserializeValue(resPath.Type, value);
        var report = BeforePathWrite(user, path, resPath);
        resPath.Set(newValue);
        report?.Invoke(newValue);
    }

    public object? InvokePath(string path, string arguments)
    {
        return InvokePath(path, arguments, null);
    }

    /// <summary>
    ///     Lupine: <see cref="InvokePath(string,string)"/> on behalf of a client, or of nobody if null.
    /// </summary>
    internal object? InvokePath(string path, string arguments, INetChannel? user)
    {
        var resPath = ResolvePath(path);

        if (resPath == null)
            return null;

        var args = ParseArguments(arguments);

        var desArgs =
            DeserializeArguments(resPath.InvokeParameterTypes, (int)resPath.InvokeOptionalParameters, args);

        var report = BeforePathInvoke(user, path, resPath, arguments);
        var result = resPath.Invoke(desArgs);
        report?.Invoke();
        return result;
    }

    /// <summary>
    ///     Lupine: called before a path is written. What it returns is called with the value given, once the write has
    ///     succeeded.
    /// </summary>
    protected virtual Action<object?>? BeforePathWrite(INetChannel? user, string path, ViewVariablesPath target) => null;

    /// <summary>
    ///     Lupine: called before a path is invoked. What it returns is called once the invocation has succeeded.
    /// </summary>
    protected virtual Action? BeforePathInvoke(INetChannel? user, string path, ViewVariablesPath target, string arguments) => null;

    /// <summary>
    ///     Figures out which VV traits an object type has. This method is in shared so the client and server agree on this mess.
    /// </summary>
    /// <seealso cref="ViewVariablesBlobMetadata.Traits"/>
    public ICollection<object> TraitIdsFor(Type type)
    {
        if (!_cachedTraits.TryGetValue(type, out var traits))
        {
            traits = new HashSet<object>();
            _cachedTraits.Add(type, traits);
            if (ViewVariablesUtility.TypeHasVisibleMembers(type))
            {
                traits.Add(ViewVariablesTraits.Members);
            }

            if (typeof(IEnumerable).IsAssignableFrom(type))
            {
                traits.Add(ViewVariablesTraits.Enumerable);
            }

            if (typeof(NetEntity).IsAssignableFrom(type))
            {
                traits.Add(ViewVariablesTraits.Entity);
            }
        }

        return traits;
    }

    void IPostInjectInit.PostInject()
    {
        Sawmill = _logMan.GetSawmill("vv");
    }
}
