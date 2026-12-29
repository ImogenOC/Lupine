using NUnit.Framework;
using Robust.Shared;
using Robust.Shared.Configuration;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.Shared.Physics;
using Robust.UnitTesting.Server;

namespace Robust.UnitTesting.Shared.Physics;

/// <summary>
/// Lupine: physics.tree_refit reaches the trees of maps and grids that are there already and of new ones.
/// </summary>
[TestFixture]
internal sealed class TreeRefit_Test
{
    [Test]
    public void SettingReachesEveryTree()
    {
        var sim = RobustServerSimulation.NewSimulation().InitializeInstance();
        var entMan = sim.Resolve<IEntityManager>();
        var cfg = sim.Resolve<IConfigurationManager>();
        var maps = entMan.System<SharedMapSystem>();

        var map = maps.CreateMap(out var mapId);
        cfg.SetCVar(CVars.PhysicsTreeRefit, false);
        AssertTrees(map, false);

        var grid = maps.CreateGridEntity(mapId).Owner;
        AssertTrees(grid, false);

        cfg.SetCVar(CVars.PhysicsTreeRefit, true);
        AssertTrees(map, true);
        AssertTrees(grid, true);
        AssertTrees(maps.CreateGridEntity(mapId).Owner, true);

        void AssertTrees(EntityUid uid, bool refit)
        {
            var broadphase = entMan.GetComponent<BroadphaseComponent>(uid);
            Assert.Multiple(() =>
            {
                Assert.That(broadphase.DynamicTree.Tree.RefitMoves, Is.EqualTo(refit));
                Assert.That(broadphase.StaticTree.Tree.RefitMoves, Is.EqualTo(refit));
                Assert.That(broadphase.SundriesTree._b2Tree.RefitMoves, Is.EqualTo(refit));
                Assert.That(broadphase.StaticSundriesTree._b2Tree.RefitMoves, Is.EqualTo(refit));
            });
        }
    }
}
