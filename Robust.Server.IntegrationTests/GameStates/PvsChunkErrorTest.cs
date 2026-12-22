using System;
using System.Linq;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.GameStates;
using Robust.Shared;
using Robust.Shared.GameObjects;
using Robust.Shared.Log;
using Robust.Shared.Map;
using Robust.Shared.Player;
using Serilog.Events;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: a PVS chunk that can't be built, or not completely, is still sent and is built again. It used to stay queued,
/// which hid its area from every player for good.
/// </summary>
public sealed class PvsChunkErrorTest : RobustIntegrationTest
{
    /// <summary>
    /// Entities that no longer exist, attached to the map itself and to another entity in the chunk.
    /// </summary>
    [Test]
    public async Task DeadEntityIsLeftOutAndTheRestIsSent([Values] bool nested)
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var (player, session) = await Join(client, server);
        var pvs = server.System<PvsSystem>();
        PvsChunk chunk = default!;
        EntityUid dead = default;
        EntityUid holder = default;
        EntityUid added = default;
        await server.WaitPost(() =>
        {
            dead = server.EntMan.Spawn();
            server.EntMan.DeleteEntity(dead);

            chunk = GetChunk(pvs, session, player);
            var coords = server.EntMan.GetComponent<TransformComponent>(player).Coordinates;
            holder = server.EntMan.SpawnAttachedTo(null, coords);
            added = server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(holder, default));

            if (nested)
                server.EntMan.GetComponent<TransformComponent>(holder).AddChild(dead);
            else
                chunk.Children.Add(dead);
        });

        await RunTicksSync(server, client, 10);

        Assert.That(Holds(client, server, holder), "an entity in the chunk was not sent");
        Assert.That(Holds(client, server, added), "an entity under another was not sent");

        await server.WaitAssertion(() =>
        {
            Assert.That(chunk.Dead, Is.EqualTo(new[] { dead }));
            Assert.That(chunk.Contents.Select(x => x.Uid), Is.EquivalentTo(new[] { player, holder, added }));
            Assert.That(chunk.LodCounts, Is.EqualTo(new[] { 0, 0, 2, 3, 3 }));

            server.EntMan.GetComponent<TransformComponent>(holder).RemoveChild(dead);
            chunk.Children.Remove(dead);
        });
    }

    [Test]
    public async Task FailedBuildIsTriedAgain()
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var (player, session) = await Join(client, server);
        var pvs = server.System<PvsSystem>();

        await server.WaitAssertion(() =>
        {
            var chunk = GetChunk(pvs, session, player);
            var children = chunk.Children;
            chunk.MarkDirty();
            chunk.Children = null!;

            pvs.GetVisibleChunks();
            Assert.That(() => pvs.ProcessVisibleChunksSequential(), Throws.TypeOf<NullReferenceException>());

            Assert.That(chunk.UpdateQueued, Is.False);
            Assert.That(chunk.Contents, Is.Empty);
            Assert.That(chunk.LodCounts, Is.All.Zero);

            chunk.Children = children;
            pvs.GetVisibleChunks();
            pvs.ProcessVisibleChunksSequential();
            Assert.That(chunk.Contents.Select(x => x.Uid), Does.Contain(player));
        });

        var added = await SpawnNextTo(server, player);
        await RunTicksSync(server, client, 10);
        Assert.That(Holds(client, server, added));
    }

    /// <summary>
    /// A chunk that can't be built is tried again every tick, but logged once.
    /// </summary>
    [Test]
    public async Task RepeatedFailureIsLoggedOnce()
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var (player, session) = await Join(client, server);
        var pvs = server.System<PvsSystem>();
        var root = server.ResolveDependency<ILogManager>().RootSawmill;
        var log = new LogCatcher();

        await server.WaitAssertion(() =>
        {
            var chunk = GetChunk(pvs, session, player);
            var children = chunk.Children;
            root.AddHandler(log);

            for (var i = 0; i < 5; i++)
            {
                chunk.MarkDirty();
                chunk.Children = null!;
                pvs.GetVisibleChunks();
                pvs.ProcessVisibleChunks();
            }

            root.RemoveHandler(log);
            chunk.Children = children;
        });

        Assert.That(log.CaughtLogs.Count(l => l.Level >= LogEventLevel.Error), Is.EqualTo(1));
    }

    /// <summary>
    /// Something else fails between queueing the chunks and updating them.
    /// </summary>
    [Test]
    public async Task InterruptedTickLeavesNoChunkQueued()
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var (player, _) = await Join(client, server);

        await server.WaitPost(() => server.System<PvsSystem>().GetVisibleChunks());
        var added = await SpawnNextTo(server, player);
        await RunTicksSync(server, client, 10);
        Assert.That(Holds(client, server, added));
    }

    /// <summary>
    /// A build that is cut short leaves entities behind, on a chunk that is already dirty.
    /// </summary>
    [Test]
    public async Task PartialContentsAndFlagsAreCleared()
    {
        await using var pair = await StartPair();
        var (client, server) = pair;
        var (player, session) = await Join(client, server);

        await server.WaitAssertion(() =>
        {
            var entMan = server.EntMan;
            var metas = entMan.GetEntityQuery<MetaDataComponent>();
            var xforms = entMan.GetEntityQuery<TransformComponent>();
            var other = GetChunk(server.System<PvsSystem>(), session, player);

            var chunk = new PvsChunk();
            chunk.Initialize(other.Location, metas, xforms);
            chunk.Children.Add(player);
            chunk.AttachedChunkEntity = entMan.Spawn();

            Assert.That(() => chunk.PopulateContents(metas, default), Throws.TypeOf<NullReferenceException>());
            Assert.That(chunk.Contents, Is.Not.Empty, "precondition");
            chunk.ClearContents();
            Assert.That(chunk.Contents, Is.Empty);

            chunk.PopulateContents(metas, xforms);
            Assert.That(chunk.Contents, Has.Count.EqualTo(2));

            chunk.UpdateQueued = true;
            chunk.Wipe();
            Assert.That(chunk.Dirty);
            Assert.That(chunk.UpdateQueued, Is.False);
            Assert.That(chunk.Contents, Is.Empty);
            Assert.That(chunk.LodCounts, Is.All.Zero);
        });
    }

    private Task<ConnectedIntegrationPair> StartPair()
    {
        // The errors are logged on purpose; these tests are about what the client still gets.
        var serverOptions = new ServerIntegrationOptions { Pool = false, FailureLogLevel = LogLevel.Fatal };
        serverOptions.CVarOverrides[CVars.NetPVS.Name] = "true";
        return StartConnectedPair(serverOptions, new ClientIntegrationOptions { Pool = false });
    }

    /// <summary>A player on its own map, in the middle of a chunk.</summary>
    private async Task<(EntityUid Player, ICommonSession Session)> Join(
        ClientIntegrationInstance client,
        ServerIntegrationInstance server)
    {
        await RunTicksSync(server, client, 10);

        EntityUid player = default;
        ICommonSession session = default!;
        await server.WaitPost(() =>
        {
            var map = server.System<SharedMapSystem>().CreateMap();
            player = server.EntMan.SpawnAttachedTo(null, new EntityCoordinates(map, 4f, 4f));
            session = server.PlayerMan.Sessions.First();
            server.PlayerMan.SetAttachedEntity(session, player);
            server.PlayerMan.JoinGame(session);
        });

        await RunTicksSync(server, client, 10);
        Assert.That(Holds(client, server, player), "precondition");
        return (player, session);
    }

    private static async Task<EntityUid> SpawnNextTo(ServerIntegrationInstance server, EntityUid player)
    {
        EntityUid uid = default;
        await server.WaitPost(() =>
            uid = server.EntMan.SpawnAttachedTo(null, server.EntMan.GetComponent<TransformComponent>(player).Coordinates));
        return uid;
    }

    private static PvsChunk GetChunk(PvsSystem pvs, ICommonSession session, EntityUid uid)
    {
        pvs.GetVisibleChunks();
        pvs.ProcessVisibleChunksSequential();
        return pvs.PlayerData[session].ChunkSet.Single(x => x.Children.Contains(uid));
    }

    private static bool Holds(ClientIntegrationInstance client, ServerIntegrationInstance server, EntityUid uid)
    {
        return client.EntMan.TryGetEntity(server.EntMan.GetNetEntity(uid), out _);
    }
}
