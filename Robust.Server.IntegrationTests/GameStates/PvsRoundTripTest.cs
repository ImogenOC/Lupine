using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.GameObjects;
using Robust.Server.GameStates;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.Containers;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Player;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: a player who leaves a map and comes back keeps their body, what they carry and what they sit in, however soon
/// they are back. See PvsSystem.Evict.cs and PvsSystem.LeftRoots.cs.
/// </summary>
public sealed class PvsRoundTripTest : RobustIntegrationTest
{

    [Test]
    public async Task BodySurvivesRoundTrips([Values(0, 8)] int linger, [Values] bool delta, [Values] bool manyEyes)
    {
        await using var pair = await StartConnectedPair();
        var (client, server) = pair;
        var entMan = server.EntMan;
        var cEntMan = client.EntMan;
        var maps = server.System<SharedMapSystem>();
        var xforms = server.System<SharedTransformSystem>();
        var overrides = server.System<PvsOverrideSystem>();
        var containers = server.System<SharedContainerSystem>();
        var confMan = server.ResolveDependency<IConfigurationManager>();

        await server.WaitPost(() =>
        {
            confMan.SetCVar(CVars.NetPVS, true);
            confMan.SetCVar(CVars.NetPvsForceDelta, delta);
            confMan.SetCVar(CVars.NetPvsSessionForceDelta, delta);
            confMan.SetCVar(CVars.NetPvsRootLinger, linger / (float) server.Timing.TickRate);
        });
        await RunTicksSync(server, client, 10);

        ICommonSession session = default!;
        EntityUid player = default, vehicle = default, item = default, inner = default, floor = default;
        var ships = new List<EntityUid>[2];
        await server.WaitPost(() =>
        {
            session = server.PlayerMan.Sessions.First();
            for (var i = 0; i < 2; i++)
            {
                var map = maps.CreateMap();
                ships[i] = new List<EntityUid>();
                for (var n = 0; n < 5; n++)
                {
                    var grid = maps.CreateGridEntity(map);
                    maps.SetTile(grid, Vector2i.Zero, new Tile(1));
                    xforms.SetWorldPosition(grid.Owner, new Vector2(n * 10, 0));
                    overrides.SetRangeLimited(grid.Owner, true);
                    ships[i].Add(grid.Owner);
                }
            }

            floor = entMan.SpawnAttachedTo(null, new EntityCoordinates(ships[0][0], new Vector2(0.6f, 0.5f)));

            // Someone in a vehicle, who carries a bag that has something in it.
            vehicle = entMan.SpawnAttachedTo(null, new EntityCoordinates(ships[0][0], new Vector2(0.5f, 0.5f)));
            player = entMan.SpawnAttachedTo(null, new EntityCoordinates(vehicle, default));
            item = entMan.SpawnAttachedTo(null, new EntityCoordinates(player, default));
            inner = entMan.SpawnAttachedTo(null, new EntityCoordinates(item, default));
            Assert.That(containers.Insert(item, containers.EnsureContainer<Container>(player, "hand")));
            Assert.That(containers.Insert(inner, containers.EnsureContainer<Container>(item, "bag")));

            server.PlayerMan.SetAttachedEntity(session, player);
            server.PlayerMan.JoinGame(session);
            Watch(0);

            if (!manyEyes)
                return;

            // One that comes along, and one that stays far from everything.
            var far = entMan.SpawnAttachedTo(null, new EntityCoordinates(entMan.GetComponent<TransformComponent>(ships[1][0]).ParentUid, new Vector2(5000, 0)));
            server.System<ViewSubscriberSystem>().AddViewSubscriber(vehicle, session);
            server.System<ViewSubscriberSystem>().AddViewSubscriber(far, session);
        });
        await RunTicksSync(server, client, 30);
        Assert.That(client.AttachedEntity, Is.Not.Null);

        foreach (var trip in new[] { player, vehicle })
        {
            for (var ticks = 1; ticks <= 20; ticks++)
            {
                await Go(1, trip, ticks);
                await Go(0, trip, 1);

                // The body is there all the while, not only in the end.
                for (var i = 0; i < 25; i++)
                {
                    Assert.That(client.AttachedEntity, Is.Not.Null, $"no body after a trip of {ticks} ticks");
                    await RunTicksSync(server, client, 1);
                }

                await AssertSame($"a trip of {ticks} ticks");
            }
        }

        // Trips that overlap, as the content side changes what a session watches a tick after its player has moved.
        for (var ticks = 1; ticks <= 12; ticks++)
        {
            for (var n = 0; n < 6; n++)
            {
                await Go(1 - n % 2, player, ticks);
            }

            await RunTicksSync(server, client, 40);
            await AssertSame($"six hops of {ticks} ticks");
        }

        // Gone for good, the grids are deleted on the client.
        await Go(1, player, 30);
        Assert.That(cEntMan.TryGetEntity(entMan.GetNetEntity(ships[0][4]), out _), Is.False, "the client kept a grid it left");

        return;

        void Watch(int place)
        {
            foreach (var grid in ships[1 - place])
            {
                overrides.RemoveForceSend(grid, session);
            }

            foreach (var grid in ships[place])
            {
                overrides.AddForceSend(grid, session);
            }
        }

        // The grids follow a tick later, as with Wolfgate's map-scoped PVS.
        async Task Go(int place, EntityUid who, int ticks)
        {
            await server.WaitPost(() => xforms.SetCoordinates(who, new EntityCoordinates(ships[place][0], new Vector2(0.5f, 0.5f))));
            await RunTicksSync(server, client, 1);
            await server.WaitPost(() => Watch(place));
            await RunTicksSync(server, client, ticks - 1);
        }

        async Task AssertSame(string what)
        {
            await client.WaitPost(() =>
            {
                Assert.That(client.AttachedEntity, Is.Not.Null, $"no body after {what}");
                Assert.That(cEntMan.GetNetEntity(client.AttachedEntity!.Value), Is.EqualTo(entMan.GetNetEntity(player)));
                foreach (var (uid, name) in new[] { (player, "body"), (item, "item"), (inner, "inner item"), (floor, "thing on the floor"), (ships[0][4], "far ship") })
                {
                    Assert.That(cEntMan.TryGetEntityData(entMan.GetNetEntity(uid), out var cUid, out var meta), $"the {name} is gone after {what}");
                    Assert.That(meta!.Flags & MetaDataFlags.Detached, Is.EqualTo(MetaDataFlags.None), $"the {name} is out of view after {what}");
                    Assert.That(cEntMan.GetNetEntity(cEntMan.GetComponent<TransformComponent>(cUid!.Value).ParentUid),
                        Is.EqualTo(entMan.GetNetEntity(entMan.GetComponent<TransformComponent>(uid).ParentUid)),
                        $"the {name} is attached to something else after {what}");
                }
            });
        }
    }


    /// <summary>
    /// A grid that the client keeps while its player is away gets what changed on it meanwhile, removed chunks too.
    /// </summary>
    [Test]
    public async Task ChangesWhileAwayArrive([Values] bool delta)
    {
        await using var pair = await StartConnectedPair();
        var (client, server) = pair;
        var entMan = server.EntMan;
        var maps = server.System<SharedMapSystem>();
        var overrides = server.System<PvsOverrideSystem>();
        var confMan = server.ResolveDependency<IConfigurationManager>();
        await server.WaitPost(() =>
        {
            confMan.SetCVar(CVars.NetPVS, true);
            confMan.SetCVar(CVars.NetPvsForceDelta, delta);
            confMan.SetCVar(CVars.NetPvsSessionForceDelta, delta);
            confMan.SetCVar(CVars.NetPvsRootLinger, 2f);
        });
        await RunTicksSync(server, client, 10);

        EntityUid grid = default;
        ICommonSession session = default!;
        await server.WaitPost(() =>
        {
            session = server.PlayerMan.Sessions.First();
            var ent = maps.CreateGridEntity(maps.CreateMap());
            grid = ent.Owner;
            for (var x = 0; x < 40; x++)
            {
                maps.SetTile(ent, new Vector2i(x, 0), new Tile(1));
            }

            overrides.SetRangeLimited(grid, true);
            overrides.AddForceSend(grid, session);
            var player = entMan.SpawnAttachedTo(null, new EntityCoordinates(maps.CreateMap(), default));
            server.PlayerMan.SetAttachedEntity(session, player);
            server.PlayerMan.JoinGame(session);
        });
        await RunTicksSync(server, client, 30);
        await AssertChunks(3);

        await server.WaitPost(() => overrides.RemoveForceSend(grid, session));
        await RunTicksSync(server, client, 5);
        await server.WaitPost(() =>
        {
            for (var x = 32; x < 40; x++)
            {
                maps.SetTile(grid, entMan.GetComponent<MapGridComponent>(grid), new Vector2i(x, 0), Tile.Empty);
            }
        });
        await RunTicksSync(server, client, 30);
        await AssertChunks(3);

        await server.WaitPost(() => overrides.AddForceSend(grid, session));
        await RunTicksSync(server, client, 10);
        await AssertChunks(2);
        return;

        async Task AssertChunks(int count)
        {
            await client.WaitPost(() => Assert.That(
                client.EntMan.GetComponent<MapGridComponent>(client.EntMan.GetEntity(entMan.GetNetEntity(grid))).Chunks,
                Has.Count.EqualTo(count)));
        }
    }
}