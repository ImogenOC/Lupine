using System.Collections.Generic;
using System.Linq;
using System.Numerics;
using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Server.GameStates;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Player;
using Robust.Shared.Timing;

namespace Robust.UnitTesting.Server.GameStates;

/// <summary>
/// Lupine: the force-sent grids a client doesn't have yet are spread over several states (net.pvs_forced_budget), and it
/// has all of them in the end. See PvsSystem.ForcedBudget.cs.
/// </summary>
public sealed class PvsForcedBudgetTest : RobustIntegrationTest
{
#if DEBUG
    private const int Grids = 60;
    private const int Budget = 20;

    /// <param name="sessionList">Whether the grids are force-sent to this player only, as map-scoped PVS does.</param>
    [Test]
    public async Task GridsAreSpreadOverStates([Values] bool sessionList, [Values] bool delta)
    {
        await using var pair = await StartConnectedPair();
        var (client, server) = pair;

        var entMan = server.EntMan;
        var cEntMan = client.EntMan;
        var maps = server.System<SharedMapSystem>();
        var xforms = server.System<SharedTransformSystem>();
        var overrides = server.System<PvsOverrideSystem>();
        var confMan = server.ResolveDependency<IConfigurationManager>();
        var stateMan = client.ResolveDependency<Robust.Client.GameStates.IClientGameStateManager>();

        server.Post(() =>
        {
            confMan.SetCVar(CVars.NetPVS, true);
            confMan.SetCVar(CVars.NetPvsForceDelta, delta);
            confMan.SetCVar(CVars.NetPvsSessionForceDelta, delta);
            confMan.SetCVar(CVars.NetPvsForcedBudget, Budget);
        });
        await RunTicksSync(server, client, 10);

        var fullStates = 0;
        var joined = GameTick.MaxValue - 10;
        var grids = new HashSet<NetEntity>();
        stateMan.GameStateApplied += args =>
        {
            // Someone who joins gets one on each tick until the first is acked.
            if (args.AppliedState.FromSequence == GameTick.Zero && args.AppliedState.ToSequence > joined + 5)
                fullStates++;
        };

        EntityUid map = default, home = default, passenger = default, carrier = default;
        ICommonSession session = default!;
        await server.WaitPost(() =>
        {
            joined = server.Timing.CurTick;
            map = maps.CreateMap();
            session = server.PlayerMan.Sessions.First();
            for (var i = 0; i < Grids; i++)
            {
                var gridEnt = maps.CreateGridEntity(map);
                maps.SetTile(gridEnt, Vector2i.Zero, new Tile(1));
                var grid = gridEnt.Owner;
                xforms.SetWorldPosition(grid, new Vector2(1000 + i * 10, 0));
                grids.Add(entMan.GetNetEntity(grid));
                carrier = grid;

                if (!sessionList)
                    continue;

                overrides.SetRangeLimited(grid, true);
                overrides.AddForceSend(grid, session);
            }

            // Force-sent, on the last of the grids, which therefore can't wait.
            passenger = entMan.SpawnAttachedTo(null, new EntityCoordinates(carrier, default));
            overrides.AddForceSend(passenger);

            var homeEnt = maps.CreateGridEntity(map);
            maps.SetTile(homeEnt, Vector2i.Zero, new Tile(1));
            home = homeEnt.Owner;
            var player = entMan.SpawnAttachedTo(null, new EntityCoordinates(home, new Vector2(0.5f, 0.5f)));
            server.PlayerMan.SetAttachedEntity(session, player);
            server.PlayerMan.JoinGame(session);
        });

        var most = await Run(6);
        Assert.That(cEntMan.TryGetEntity(entMan.GetNetEntity(home), out _), "the player's own grid had to wait");
        Assert.That(cEntMan.TryGetEntity(entMan.GetNetEntity(passenger), out var cPassenger), "a force-sent entity had to wait");
        Assert.That(cEntMan.GetNetEntity(cEntMan.GetComponent<TransformComponent>(cPassenger!.Value).ParentUid),
            Is.EqualTo(entMan.GetNetEntity(carrier)));

        most = System.Math.Max(most, await Run(40));
        await AssertAll();
        Assert.That(most, Is.InRange(1, Budget / 2 + 1), "too many new grids in one state");
        Assert.That(fullStates, Is.Zero, "client asked for a full state");

        // A change on a grid that came late still arrives.
        await server.WaitPost(() => server.System<MetaDataSystem>().SetEntityName(entMan.GetEntity(grids.First()), "renamed"));
        await RunTicksSync(server, client, 10);
        await client.WaitPost(() => Assert.That(
            cEntMan.GetComponent<MetaDataComponent>(cEntMan.GetEntity(grids.First())).EntityName,
            Is.EqualTo("renamed")));

        // The same after a full state.
        await client.WaitPost(() => stateMan.RequestFullState());
        most = await Run(60);
        await AssertAll();
        Assert.That(most, Is.InRange(1, Budget / 2 + 1), "too many new grids in the full state");
        Assert.That(fullStates, Is.Positive);
        return;

        // The most grids that one state brought.
        async Task<int> Run(int ticks)
        {
            var highest = 0;
            for (var i = 0; i < ticks; i++)
            {
                var before = Sent();
                await RunTicksSync(server, client, 1);
                var after = Sent();
                highest = System.Math.Max(highest, after < before ? after : after - before);
            }

            return highest;
        }

        int Sent()
        {
            return server.System<PvsSystem>().PlayerData.TryGetValue(session, out var data)
                ? grids.Count(x => data.DataMemory
                    .GetRef(entMan.GetComponent<MetaDataComponent>(entMan.GetEntity(x)).PvsData.Index)
                    .LastSeen != GameTick.Zero)
                : 0;
        }

        async Task AssertAll()
        {
            await client.WaitPost(() =>
            {
                foreach (var net in grids)
                {
                    Assert.That(cEntMan.TryGetEntityData(net, out var uid, out var meta), "a grid never arrived");
                    Assert.That(meta!.Flags & MetaDataFlags.Detached, Is.EqualTo(MetaDataFlags.None));
                    Assert.That(cEntMan.GetComponent<TransformComponent>(uid!.Value).ParentUid.IsValid());
                }
            });
        }
    }
#endif
}