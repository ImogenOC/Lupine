using System;
using System.Collections.Generic;
using System.Linq;
using System.Threading.Tasks;
using Moq;
using NUnit.Framework;
using Robust.Client.ViewVariables;
using Robust.Server.Console;
using Robust.Server.ViewVariables;
using Robust.Shared.Console;
using Robust.Shared.GameObjects;
using Robust.Shared.IoC;
using Robust.Shared.Log;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Robust.Shared.ViewVariables;

namespace Robust.UnitTesting.Shared.ViewVariables;

/// <summary>
/// Lupine: the server reports each change made through View Variables once, with the old and new value, and none that
/// it refused.
/// </summary>
internal sealed class ViewVariablesChangedTest : RobustIntegrationTest
{
    private ClientIntegrationInstance _client = default!;
    private ServerIntegrationInstance _server = default!;
    private ICommonSession _player = default!;
    private EntityUid _uid;
    private readonly List<ViewVariablesChange> _changes = new();

    private ViewVariablesChangedTestComponent Comp =>
        _server.EntMan.GetComponent<ViewVariablesChangedTestComponent>(_uid);

    private string CompPath => $"/entity/{_uid}/ViewVariablesChangedTest";

    [Test]
    public async Task WindowWrite()
    {
        await using var pair = await Start();
        var (session, members) = await OpenWindow(new ViewVariablesComponentSelector(
            _server.EntMan.GetNetEntity(_uid), typeof(ViewVariablesChangedTestComponent).FullName!));

        await WindowSet(session, members, nameof(Comp.Number), 5);
        Assert.That(Comp.Number, Is.EqualTo(5));
        AssertChange($"{CompPath}/Number", "1", "5");

        // The same value again is no change.
        await WindowSet(session, members, nameof(Comp.Number), 5);
        Assert.That(_changes, Is.Empty);

        // The setter's own value is reported, not the one asked for.
        await WindowSet(session, members, nameof(Comp.Clamped), 500);
        AssertChange($"{CompPath}/Clamped", "0", "10");

        await WindowSet(session, members, nameof(Comp.Text), new string('a', 1000));
        Assert.That(_changes.Single().NewValue, Has.Length.EqualTo(ViewVariablesChange.MaxTextLength));
        _changes.Clear();

        // Refused: the wrong type, a setter that throws and a property without one.
        await WindowSet(session, members, nameof(Comp.Number), "text");
        await WindowSet(session, members, nameof(Comp.Throws), 5);
        await WindowSet(session, members, nameof(Comp.GetOnly), 5);
        Assert.That(_changes, Is.Empty);
    }

    [Test]
    public async Task NestedWindowWrite()
    {
        await using var pair = await Start();
        var (session, members) = await OpenWindow(new ViewVariablesComponentSelector(
            _server.EntMan.GetNetEntity(_uid), typeof(ViewVariablesChangedTestComponent).FullName!));

        // A struct is written back to the component, which is one change and not two.
        var (inner, innerMembers) = await OpenWindow(Relative(session, members[nameof(Comp.Struct)]));
        await WindowSet(inner, innerMembers, nameof(ViewVariablesChangedTestStruct.Field), 7);
        Assert.That(Comp.Struct.Field, Is.EqualTo(7));
        AssertChange($"{CompPath}/Struct/Field", "0", "7");

        // A struct behind a property without a setter can't be: only the server's copy of it changes.
        (inner, innerMembers) = await OpenWindow(Relative(session, members[nameof(Comp.GetOnlyStruct)]));
        await WindowSet(inner, innerMembers, nameof(ViewVariablesChangedTestStruct.Field), 7);
        Assert.That(_changes, Is.Empty);

        // An object behind one still changes.
        (inner, innerMembers) = await OpenWindow(Relative(session, members[nameof(Comp.GetOnlyObject)]));
        await WindowSet(inner, innerMembers, nameof(ViewVariablesChangedTestObject.Field), 7);
        Assert.That(Comp.GetOnlyObject.Field, Is.EqualTo(7));
        AssertChange($"{CompPath}/GetOnlyObject/Field", "0", "7");
    }

    [Test]
    public async Task ReadOnlyMemberIsRefused()
    {
        await using var pair = await Start();
        var (session, members) = await OpenWindow(new ViewVariablesComponentSelector(
            _server.EntMan.GetNetEntity(_uid), typeof(ViewVariablesChangedTestComponent).FullName!));

        await WindowSet(session, members, nameof(Comp.ReadOnly), 5);
        Assert.That(Comp.ReadOnly, Is.Zero);
        Assert.That(_changes, Is.Empty);

        // The window can edit the fields of a struct in a read-only member.
        var (inner, innerMembers) = await OpenWindow(Relative(session, members[nameof(Comp.ReadOnlyStruct)]));
        await WindowSet(inner, innerMembers, nameof(ViewVariablesChangedTestStruct.Field), 7);
        Assert.That(Comp.ReadOnlyStruct.Field, Is.EqualTo(7));
        AssertChange($"{CompPath}/ReadOnlyStruct/Field", "0", "7");
    }

    [Test]
    public async Task LostPermissionClosesWindows([Values] bool write)
    {
        await using var pair = await Start();
        var selector = new ViewVariablesComponentSelector(
            _server.EntMan.GetNetEntity(_uid), typeof(ViewVariablesChangedTestComponent).FullName!);
        var (session, members) = await OpenWindow(selector);
        var (other, _) = await OpenWindow(selector);

        await _server.WaitPost(() =>
            _server.ResolveDependency<IConGroupController>().Implementation = Permissions(false));

        Task<ViewVariablesBlob>? data = null;
        if (write)
        {
            await WindowSet(session, members, nameof(Comp.Number), 5);
        }
        else
        {
            await _client.WaitPost(() => data = _client.ResolveDependency<IClientViewVariablesManagerInternal>()
                .RequestData(session, new ViewVariablesRequestMembers()));
            await RunTicksSync(_server, _client, 10);
        }

        Assert.Multiple(() =>
        {
            Assert.That(Comp.Number, Is.EqualTo(1));
            Assert.That(_changes, Is.Empty);
            Assert.That(data?.IsCompleted, Is.Not.True);
            Assert.That(session.Closed);
            Assert.That(other.Closed);
        });
    }

    [Test]
    public async Task PathWrite()
    {
        await using var pair = await Start();
        await PathSet("Number", "5");
        Assert.That(Comp.Number, Is.EqualTo(5));
        AssertChange($"{CompPath}/Number", "1", "5");

        await PathSet("Dict[a]", "3");
        AssertChange($"{CompPath}/Dict[a]", null, "3");

        // Refused, or without effect.
        await PathSet("ReadOnly", "5");
        await PathSet("Hidden", "5");
        await PathSet("Throws", "5");
        await PathSet("Struct/Field", "5");
        await PathSet("Missing", "5");
        Assert.That(Comp.Struct.Field, Is.Zero);
        Assert.That(_changes, Is.Empty);

        _server.ResolveDependency<IConGroupController>().Implementation = Permissions(false);
        await PathSet("Number", "6");
        Assert.That(Comp.Number, Is.EqualTo(5));
        Assert.That(_changes, Is.Empty);
    }

    [Test]
    public async Task ServerWriteAndCommand()
    {
        await using var pair = await Start();
        await _server.WaitPost(() =>
            _server.ResolveDependency<IViewVariablesManager>().WritePath($"{CompPath}/Number", "5"));
        AssertChange($"{CompPath}/Number", "1", "5", byPlayer: false);

        await _server.WaitPost(() =>
            _server.ResolveDependency<IServerConsoleHost>().ExecuteCommand(_player, $"vvwrite {CompPath}/Number 6"));
        AssertChange($"{CompPath}/Number", "5", "6");
    }

    [Test]
    public async Task PathInvoke()
    {
        await using var pair = await Start();
        await Invoke("Method", "4");
        Assert.That(Comp.Number, Is.EqualTo(4));
        AssertChange($"{CompPath}/Method", null, "4", ViewVariablesChangeKind.Invoke);

        // Refused: a method that can only be seen, and too few arguments.
        await Invoke("ReadOnlyMethod", "4");
        await Invoke("Method", "");
        Assert.That(_changes, Is.Empty);

        await _client.WaitPost(() =>
            _client.ResolveDependency<IViewVariablesManager>().InvokeRemotePath($"/entity/{_uid}/Delete", ""));
        await RunTicksSync(_server, _client, 10);
        Assert.That(_server.EntMan.EntityExists(_uid), Is.False);
        AssertChange($"/entity/{_uid}/Delete", null, "", ViewVariablesChangeKind.Invoke);

        async Task Invoke(string method, string arguments)
        {
            await _client.WaitPost(() => _client.ResolveDependency<IViewVariablesManager>()
                .InvokeRemotePath($"{CompPath}/{method}", arguments));
            await RunTicksSync(_server, _client, 10);
        }
    }

    [Test]
    public async Task ThrowingListenerBreaksNothing()
    {
        await using var pair = await Start();
        var manager = _server.ResolveDependency<IServerViewVariablesManager>();
        var last = 0;
        await _server.WaitPost(() =>
        {
            manager.Changed += _ => throw new InvalidOperationException("Test exception in a listener");
            manager.Changed += _ => last++;
        });

        Task? write = null;
        await _client.WaitPost(() => write = _client.ResolveDependency<IViewVariablesManager>()
            .WriteRemotePath($"{CompPath}/Number", "5"));
        await RunTicksSync(_server, _client, 10);

        Assert.That(write!.IsCompletedSuccessfully);
        Assert.That(Comp.Number, Is.EqualTo(5));
        Assert.That(last, Is.EqualTo(1));
        AssertChange($"{CompPath}/Number", "1", "5");
    }

    private void AssertChange(
        string path,
        string? oldValue,
        string newValue,
        ViewVariablesChangeKind kind = ViewVariablesChangeKind.Write,
        bool byPlayer = true)
    {
        Assert.That(_changes, Has.Count.EqualTo(1));
        var change = _changes[0];
        _changes.Clear();

        Assert.Multiple(() =>
        {
            Assert.That(change.Path, Is.EqualTo(path));
            Assert.That(change.OldValue, Is.EqualTo(oldValue));
            Assert.That(change.NewValue, Is.EqualTo(newValue));
            Assert.That(change.Kind, Is.EqualTo(kind));
            Assert.That(change.Player, Is.EqualTo(byPlayer ? _player : null));
            Assert.That(change.Entity?.Uid, Is.EqualTo(_uid));
            Assert.That(change.Entity?.Deleted, Is.False);
        });
    }

    private async Task PathSet(string member, string value)
    {
        await _client.WaitPost(() => _client.ResolveDependency<IViewVariablesManager>()
            .WriteRemotePath($"{CompPath}/{member}", value));
        await RunTicksSync(_server, _client, 10);
    }

    private async Task WindowSet(
        ViewVariablesRemoteSession session,
        Dictionary<string, int> members,
        string member,
        object value)
    {
        await _client.WaitPost(() => _client.ResolveDependency<IClientViewVariablesManagerInternal>()
            .ModifyRemote(session, new object[] { new ViewVariablesMemberSelector(members[member]) }, value));
        await RunTicksSync(_server, _client, 10);
    }

    private static ViewVariablesSessionRelativeSelector Relative(ViewVariablesRemoteSession session, int member)
    {
        return new ViewVariablesSessionRelativeSelector(session.SessionId,
            new object[] { new ViewVariablesMemberSelector(member) });
    }

    /// <summary>Opens a session as the window does, and returns the index of each member.</summary>
    private async Task<(ViewVariablesRemoteSession, Dictionary<string, int>)> OpenWindow(
        ViewVariablesObjectSelector selector)
    {
        var manager = _client.ResolveDependency<IClientViewVariablesManagerInternal>();

        Task<ViewVariablesRemoteSession>? request = null;
        await _client.WaitPost(() => request = manager.RequestSession(selector));
        await RunTicksSync(_server, _client, 10);
        Assert.That(request!.IsCompletedSuccessfully);
        var session = await request;

        Task<ViewVariablesBlob>? data = null;
        await _client.WaitPost(() => data = manager.RequestData(session, new ViewVariablesRequestMembers()));
        await RunTicksSync(_server, _client, 10);
        Assert.That(data!.IsCompletedSuccessfully);

        var members = ((ViewVariablesBlobMembers) await data).MemberGroups
            .SelectMany(group => group.groupMembers)
            .ToDictionary(member => member.Name, member => member.PropertyIndex);
        return (session, members);
    }

    private static IConGroupControllerImplementation Permissions(bool allowed)
    {
        var permissions = new Mock<IConGroupControllerImplementation>();
        permissions.Setup(p => p.CanCommand(It.IsAny<ICommonSession>(), It.IsAny<string>())).Returns(allowed);
        return permissions.Object;
    }

    private async Task<ConnectedIntegrationPair> Start()
    {
        // Refused writes log errors.
        var pair = await StartConnectedPair(
            new ServerIntegrationOptions { Pool = false, FailureLogLevel = LogLevel.Fatal },
            new ClientIntegrationOptions { Pool = false });
        (_client, _server) = pair;
        _changes.Clear();
        await RunTicksSync(_server, _client, 10);

        await _server.WaitPost(() =>
        {
            var map = _server.System<SharedMapSystem>().CreateMap();
            _uid = _server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, default));
            _server.EntMan.AddComponent<ViewVariablesChangedTestComponent>(_uid);
            _player = _server.PlayerMan.Sessions.Single();
            _server.PlayerMan.JoinGame(_player);
            _server.ResolveDependency<IConGroupController>().Implementation = Permissions(true);
            _server.ResolveDependency<IServerViewVariablesManager>().Changed += _changes.Add;
        });

        await RunTicksSync(_server, _client, 10);
        return pair;
    }
}

[RegisterComponent]
public sealed partial class ViewVariablesChangedTestComponent : Component
{
    [ViewVariables(VVAccess.ReadWrite)]
    public int Number = 1;

    [ViewVariables(VVAccess.ReadWrite)]
    public string Text = string.Empty;

    [ViewVariables(VVAccess.ReadWrite)]
    public Dictionary<string, int> Dict = new();

    [ViewVariables(VVAccess.ReadWrite)]
    public ViewVariablesChangedTestStruct Struct;

    [ViewVariables]
    public ViewVariablesChangedTestStruct GetOnlyStruct => new();

    [ViewVariables]
    public ViewVariablesChangedTestObject GetOnlyObject { get; } = new();

    [ViewVariables]
    public int GetOnly => 1;

    [ViewVariables]
    public int ReadOnly;

    [ViewVariables]
    public ViewVariablesChangedTestStruct ReadOnlyStruct;

    public int Hidden;

    private int _clamped;

    [ViewVariables(VVAccess.ReadWrite)]
    public int Clamped
    {
        get => _clamped;
        set => _clamped = Math.Min(value, 10);
    }

    [ViewVariables(VVAccess.ReadWrite)]
    public int Throws
    {
        get => 1;
        set => throw new InvalidOperationException("Test exception in a setter");
    }

    [ViewVariables(VVAccess.ReadWrite)]
    public void Method(int number)
    {
        Number = number;
    }

    [ViewVariables]
    public void ReadOnlyMethod(int number)
    {
        Number = number;
    }
}

public struct ViewVariablesChangedTestStruct
{
    [ViewVariables(VVAccess.ReadWrite)]
    public int Field;
}

public sealed class ViewVariablesChangedTestObject
{
    [ViewVariables(VVAccess.ReadWrite)]
    public int Field;
}
