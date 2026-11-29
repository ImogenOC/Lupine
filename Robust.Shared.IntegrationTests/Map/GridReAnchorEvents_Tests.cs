using System.Collections.Generic;
using System.Linq;
using NUnit.Framework;
using Robust.Server.Physics;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Reflection;
using Robust.UnitTesting.Server;

namespace Robust.UnitTesting.Shared.Map;

/// <summary>
/// Lupine: since v292 a merge or split moves anchored entities with an unanchor and an anchor, so their handlers run
/// mid-move. A handler that takes other entities off the same tile must not break the walk over that tile.
/// </summary>
[Parallelizable(ParallelScope.All | ParallelScope.Fixtures)]
[TestFixture]
internal sealed partial class GridReAnchorEvents_Tests
{
    private static ISimulation GetSim()
    {
        var sim = RobustServerSimulation.NewSimulation()
            .RegisterComponents(f =>
            {
                f.RegisterClass<DropPartnersComponent>();
                f.RegisterClass<RecordReanchorComponent>();
            })
            .RegisterEntitySystems(f => f.LoadExtraSystemType<DropPartnersSystem>())
            .InitializeInstance();

        sim.Resolve<IConfigurationManager>().SetCVar(CVars.GridSplitting, true);
        return sim;
    }

    /// <summary>
    /// Anchors two partners and then a dropper on one tile, so the reverse walk reaches the dropper first and its
    /// unanchor takes both partners off the tile.
    /// </summary>
    private static (EntityUid Dropper, EntityUid[] Partners) SpawnTile(IEntityManager entMan, EntityUid grid, Vector2i tile)
    {
        var xforms = entMan.System<SharedTransformSystem>();
        var coords = new EntityCoordinates(grid, tile.X + 0.5f, tile.Y + 0.5f);
        var partners = new EntityUid[2];
        for (var i = 0; i < partners.Length; i++)
        {
            partners[i] = entMan.SpawnAtPosition(null, coords);
            Assert.That(xforms.AnchorEntity(partners[i]), Is.True);
        }

        var dropper = entMan.SpawnAtPosition(null, coords);
        entMan.AddComponent<DropPartnersComponent>(dropper).Partners.AddRange(partners);
        Assert.That(xforms.AnchorEntity(dropper), Is.True);
        return (dropper, partners);
    }

    [Test]
    public void MergeSurvivesHandlerUnanchoringTileNeighbours()
    {
        var sim = GetSim();
        var entMan = sim.Resolve<IEntityManager>();
        var maps = entMan.System<SharedMapSystem>();
        var mapId = sim.CreateMap().MapId;
        var grid1 = maps.CreateGridEntity(mapId);
        var grid2 = maps.CreateGridEntity(mapId);
        var tiles = new List<(Vector2i, Tile)>();
        for (var y = 0; y < 3; y++)
        {
            tiles.Add((new Vector2i(0, y), new Tile(1)));
        }

        maps.SetTiles(grid1, tiles);
        maps.SetTiles(grid2, tiles);
        var (dropper, partners) = SpawnTile(entMan, grid2, Vector2i.Zero);

        Assert.DoesNotThrow(() => entMan.System<GridFixtureSystem>()
            .Merge(grid1.Owner, grid2.Owner, new Vector2i(0, 3), Angle.Zero, grid1.Comp, grid2.Comp));

        Assert.Multiple(() =>
        {
            Assert.That(maps.GetAllGrids(mapId).Count(), Is.EqualTo(1));
            var xform = entMan.GetComponent<TransformComponent>(dropper);
            Assert.That(xform.ParentUid, Is.EqualTo(grid1.Owner));
            Assert.That(xform.Anchored, Is.True);
            Assert.That(maps.TileIndicesFor(grid1.Owner, grid1.Comp, xform.Coordinates), Is.EqualTo(new Vector2i(0, 3)));
            foreach (var partner in partners)
            {
                Assert.That(entMan.GetComponent<TransformComponent>(partner).ParentUid, Is.EqualTo(grid1.Owner),
                    "A partner knocked loose mid-merge should still move with the merged grid.");
            }
        });
    }

    [Test]
    public void SplitSurvivesHandlerUnanchoringTileNeighbours()
    {
        var sim = GetSim();
        var entMan = sim.Resolve<IEntityManager>();
        var maps = entMan.System<SharedMapSystem>();
        var mapId = sim.CreateMap().MapId;
        var grid = maps.CreateGridEntity(mapId);
        for (var x = 0; x < 4; x++)
        {
            maps.SetTile(grid, new Vector2i(x, 0), new Tile(1));
        }

        // Tile 0 ends up as the smaller piece, which leaves for a new grid.
        var (dropper, partners) = SpawnTile(entMan, grid, Vector2i.Zero);

        Assert.DoesNotThrow(() => maps.SetTile(grid, new Vector2i(1, 0), Tile.Empty));

        Assert.Multiple(() =>
        {
            Assert.That(maps.GetAllGrids(mapId).Count(), Is.EqualTo(2));
            var xform = entMan.GetComponent<TransformComponent>(dropper);
            Assert.That(xform.ParentUid, Is.Not.EqualTo(grid.Owner));
            Assert.That(entMan.HasComponent<MapGridComponent>(xform.ParentUid), Is.True);
            Assert.That(xform.Anchored, Is.True);
            foreach (var partner in partners)
            {
                Assert.That(entMan.GetComponent<TransformComponent>(partner).ParentUid, Is.EqualTo(xform.ParentUid),
                    "A partner knocked loose mid-split should still go with its tile.");
            }
        });
    }

    [Test]
    public void SplitMarksOnlyTheMovedEntityAsReanchoring()
    {
        var sim = GetSim();
        var entMan = sim.Resolve<IEntityManager>();
        var maps = entMan.System<SharedMapSystem>();
        var xforms = entMan.System<SharedTransformSystem>();
        var mapId = sim.CreateMap().MapId;
        var grid = maps.CreateGridEntity(mapId);
        for (var x = 0; x < 4; x++)
        {
            maps.SetTile(grid, new Vector2i(x, 0), new Tile(1));
        }

        var moved = entMan.SpawnAtPosition(null, new EntityCoordinates(grid, 0.5f, 0.5f));
        var record = entMan.AddComponent<RecordReanchorComponent>(moved);
        Assert.That(xforms.AnchorEntity(moved), Is.True);
        var stays = entMan.SpawnAtPosition(null, new EntityCoordinates(grid, 3.5f, 0.5f));
        var staysRecord = entMan.AddComponent<RecordReanchorComponent>(stays);
        Assert.That(xforms.AnchorEntity(stays), Is.True);
        record.Events.Clear();
        staysRecord.Events.Clear();

        maps.SetTile(grid, new Vector2i(1, 0), Tile.Empty);

        var fixtures = entMan.System<GridFixtureSystem>();
        Assert.Multiple(() =>
        {
            Assert.That(record.Events, Is.EqualTo(new[] { (false, true), (true, true) }),
                "Both legs of the move should report the entity as re-anchoring.");
            Assert.That(staysRecord.Events, Is.Empty);
            Assert.That(fixtures.IsReanchoring(moved), Is.False, "The flag should clear once the move is done.");
        });

        xforms.Unanchor(moved);
        Assert.That(record.Events[^1], Is.EqualTo((false, false)), "A real unanchor is not a re-anchor.");
    }

    [Reflect(false)]
    private sealed partial class RecordReanchorComponent : Component
    {
        public readonly List<(bool Anchored, bool Reanchoring)> Events = new();
    }

    [Reflect(false)]
    private sealed partial class DropPartnersComponent : Component
    {
        public readonly List<EntityUid> Partners = new();
    }

    /// <summary>Unanchors the partners whenever the dropper is unanchored, like a wall taking its fixtures down.</summary>
    [Reflect(false)]
    private sealed class DropPartnersSystem : EntitySystem
    {
        public override void Initialize()
        {
            SubscribeLocalEvent<DropPartnersComponent, AnchorStateChangedEvent>(OnAnchorChanged);
            SubscribeLocalEvent<RecordReanchorComponent, AnchorStateChangedEvent>(OnRecord);
        }

        private void OnRecord(Entity<RecordReanchorComponent> ent, ref AnchorStateChangedEvent args)
        {
            if (!args.Detaching)
                ent.Comp.Events.Add((args.Anchored, EntityManager.System<GridFixtureSystem>().IsReanchoring(ent)));
        }

        private void OnAnchorChanged(Entity<DropPartnersComponent> ent, ref AnchorStateChangedEvent args)
        {
            if (args.Anchored || args.Detaching)
                return;

            var xforms = EntityManager.System<SharedTransformSystem>();
            foreach (var partner in ent.Comp.Partners)
            {
                if (Transform(partner).Anchored)
                    xforms.Unanchor(partner);
            }
        }
    }
}
