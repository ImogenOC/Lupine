using System.Threading.Tasks;
using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Robust.UnitTesting.Shared.Map;

/// <summary>
/// Lupine: the server keeps the tiles it sent of a chunk for the next player, and lists a grid's recent chunks once per
/// tick. Everyone still gets what is on the grid. See SharedMapSystem.States.cs.
/// </summary>
[TestFixture]
internal sealed class GridSharedStateTest : RobustIntegrationTest
{
    [Test]
    public async Task StatesHoldWhatIsOnTheGrid()
    {
        var server = StartServer();
        await server.WaitIdleAsync();
        var maps = server.System<SharedMapSystem>();
        var random = new System.Random(1229);
        Entity<MapGridComponent> grid = default;

        await server.WaitPost(() =>
        {
            maps.CreateMap(out var mapId);
            grid = maps.CreateGridEntity(mapId);
            grid.Comp.CanSplit = false;
            for (var i = 0; i < 12; i++)
            {
                maps.SetTile(grid, new Vector2i(i * 16, 0), new Tile(1));
            }
        });

        for (var tick = 0; tick < 40; tick++)
        {
            await server.WaitRunTicks(1);
            await server.WaitPost(() =>
            {
                // On some ticks nothing changes.
                for (var i = random.Next(4); i > 0; i--)
                {
                    var chunk = random.Next(12);
                    var tile = new Tile(random.Next(3));

                    // Some chunks go and come back.
                    if (tile.IsEmpty && chunk > 0)
                    {
                        for (var x = 0; x < 3; x++)
                        {
                            maps.SetTile(grid, new Vector2i(chunk * 16 + x, 0), tile);
                        }
                    }
                    else if (!tile.IsEmpty)
                    {
                        maps.SetTile(grid, new Vector2i(chunk * 16 + random.Next(3), 0), tile);
                    }
                }

                // The newest first, so that later ones need an older list than there is.
                var cur = server.Timing.CurTick;
                maps.BeginStates();
                for (uint age = 0; age < 25 && age < cur.Value; age++)
                {
                    Check(server.EntMan, grid, cur - age);
                }

                Check(server.EntMan, grid, GameTick.Zero);
                maps.EndStates();
            });
        }
    }

    [Test]
    public async Task ChangedTileMakesANewCopy()
    {
        var server = StartServer();
        await server.WaitIdleAsync();
        var maps = server.System<SharedMapSystem>();

        await server.WaitPost(() =>
        {
            maps.CreateMap(out var mapId);
            var grid = maps.CreateGridEntity(mapId);
            grid.Comp.CanSplit = false; // the two tiles don't touch
            maps.SetTile(grid, Vector2i.Zero, new Tile(1));

            var first = Tiles(server.EntMan, grid);
            Assert.That(Tiles(server.EntMan, grid), Is.SameAs(first), "nothing changed, so there is one copy for everyone");

            maps.SetTile(grid, new Vector2i(2, 5), new Tile(2));
            var second = Tiles(server.EntMan, grid);
            Assert.That(second, Is.Not.SameAs(first));
            Assert.That(first[2 * 16 + 5].IsEmpty, "a state that was built already must not change");
            Assert.That(second[2 * 16 + 5].TypeId, Is.EqualTo(2));
            Assert.That(second[0].TypeId, Is.EqualTo(1));
        });
    }

    private static Tile[] Tiles(IEntityManager entMan, Entity<MapGridComponent> grid)
    {
        var state = (MapGridComponentState) entMan.GetComponentState(entMan.EventBus, grid.Comp, null, GameTick.Zero)!;
        return state.FullGridData[Vector2i.Zero].TileData!;
    }

    private static void Check(IEntityManager entMan, Entity<MapGridComponent> grid, GameTick from)
    {
        var state = entMan.GetComponentState(entMan.EventBus, grid.Comp, null, from);
        var full = from <= grid.Comp.CreationTick;
        var data = full ? ((MapGridComponentState) state!).FullGridData : ((MapGridComponentDeltaState) state!).ChunkData;

        if (!full && grid.Comp.LastTileModifiedTick < from)
        {
            Assert.That(data, Is.Null);
            return;
        }

        var expected = 0;
        foreach (var (index, chunk) in grid.Comp.Chunks)
        {
            if (!full && chunk.LastTileModifiedTick < from)
            {
                Assert.That(data, Does.Not.ContainKey(index));
                continue;
            }

            expected++;
            var tiles = data![index].TileData!;
            Assert.That(tiles, Has.Length.EqualTo(256));
            for (var i = 0; i < tiles.Length; i++)
            {
                if (tiles[i] != chunk.Tiles[i / 16, i % 16])
                    Assert.Fail($"Tile {i} of chunk {index} is {tiles[i]}");
            }
        }

        // The rest are chunks that are gone.
        foreach (var (index, chunk) in data!)
        {
            if (!chunk.IsDeleted())
                continue;

            expected++;
            Assert.That(grid.Comp.Chunks, Does.Not.ContainKey(index));
        }

        Assert.That(data, Has.Count.EqualTo(expected));
    }
}
