using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.Shared.Map;
using Robust.UnitTesting;
using Robust.UnitTesting.Server;

namespace Robust.Shared.IntegrationTests.GameObjects;

public sealed partial class EntityQueryTests : RobustIntegrationTest
{
    [Test]
    public async Task TestEntityQueryForEach()
    {
        var server = StartServer();

        await server.WaitIdleAsync();
        await server.WaitPost(() =>
        {
            var sEntManager = server.ResolveDependency<IEntityManager>();
            for (var i = 0; i < 5; i++)
            {
                var ent = sEntManager.Spawn(null, MapCoordinates.Nullspace);
                sEntManager.EnsureComponent<EntityQueryTestsAComponent>(ent);
            }

            for (var i = 0; i < 10; i++)
            {
                var ent = sEntManager.Spawn(null, MapCoordinates.Nullspace);
                sEntManager.EnsureComponent<EntityQueryTestsBComponent>(ent);
            }
        });

        await server.WaitAssertion(() =>
        {
            var sEntManager = server.ResolveDependency<IEntityManager>();
            var a = new List<Entity<EntityQueryTestsAComponent>>();
            foreach (var ent in sEntManager.EntityQueryEnumerator<EntityQueryTestsAComponent>())
            {
                Assert.That(a, Does.Not.Contain(ent));
                a.Add(ent);
            }

            Assert.That(a, Has.Count.EqualTo(5));

            var b = new List<Entity<EntityQueryTestsBComponent>>();
            foreach (var ent in sEntManager.EntityQueryEnumerator<EntityQueryTestsBComponent>())
            {
                Assert.That(b, Does.Not.Contain(ent));
                b.Add(ent);
            }

            Assert.That(b, Has.Count.EqualTo(10));

            var c = new List<Entity<EntityQueryTestsAComponent, EntityQueryTestsBComponent>>();
            foreach (var ent in sEntManager.EntityQueryEnumerator<EntityQueryTestsAComponent, EntityQueryTestsBComponent>())
            {
                c.Add(ent);
            }

            Assert.That(c, Is.Empty);
        });
    }

    /// <summary>
    /// Lupine: a loop over several components finds the same entities, each with its own components, whichever place a
    /// densely stored component has in it.
    /// </summary>
    [Test]
    public void TestDenseComponentsInAnyPlace()
    {
        var sim = RobustServerSimulation.NewSimulation()
            .RegisterComponents(factory =>
            {
                factory.RegisterClass<EntityQueryTestsAComponent>();
                factory.RegisterClass<EntityQueryTestsBComponent>();
            })
            .InitializeInstance();
        var entMan = sim.Resolve<IEntityManager>();
        var metaData = entMan.System<MetaDataSystem>();
        var map = sim.CreateMap().Uid;

        // Enough to fill several buckets of the dense arrays, with gaps.
        var live = new List<EntityUid>();
        for (var i = 0; i < 1500; i++)
        {
            var uid = entMan.SpawnEntity(null, new EntityCoordinates(map, default));
            if (i % 2 == 0)
                entMan.AddComponent<EntityQueryTestsAComponent>(uid);
            if (i % 3 == 0)
                entMan.AddComponent<EntityQueryTestsBComponent>(uid);
            if (i % 5 == 0)
                metaData.SetEntityPaused(uid, true);
            if (i % 22 == 0)
                entMan.RemoveComponent<EntityQueryTestsAComponent>(uid);
            if (i % 7 == 0)
                entMan.DeleteEntity(uid);
            else
                live.Add(uid);
        }

        var withA = live.Where(entMan.HasComponent<EntityQueryTestsAComponent>).ToHashSet();
        var withBoth = withA.Where(entMan.HasComponent<EntityQueryTestsBComponent>).ToHashSet();
        Assert.That(withBoth, Is.Not.Empty);

        CheckTwo<EntityQueryTestsAComponent, TransformComponent>(withA);
        CheckTwo<TransformComponent, EntityQueryTestsAComponent>(withA);
        CheckTwo<EntityQueryTestsAComponent, MetaDataComponent>(withA);
        CheckTwo<EntityQueryTestsAComponent, EntityQueryTestsBComponent>(withBoth);
        CheckThree<EntityQueryTestsAComponent, TransformComponent, EntityQueryTestsBComponent>(withBoth);
        CheckThree<EntityQueryTestsAComponent, EntityQueryTestsBComponent, TransformComponent>(withBoth);
        CheckThree<EntityQueryTestsAComponent, MetaDataComponent, TransformComponent>(withA);
        CheckFour<EntityQueryTestsAComponent, TransformComponent, EntityQueryTestsBComponent, MetaDataComponent>(withBoth);
        CheckFour<EntityQueryTestsAComponent, EntityQueryTestsBComponent, MetaDataComponent, TransformComponent>(withBoth);
        CheckFour<TransformComponent, MetaDataComponent, EntityQueryTestsBComponent, EntityQueryTestsAComponent>(withBoth);
        return;

        void CheckTwo<T1, T2>(HashSet<EntityUid> expected)
            where T1 : IComponent
            where T2 : IComponent
        {
            var found = new List<EntityUid>();
            var query = entMan.EntityQueryEnumerator<T1, T2>();
            while (query.MoveNext(out var uid, out var one, out var two))
            {
                found.Add(uid);
                CheckOwn(uid, one);
                CheckOwn(uid, two);
            }

            var all = new List<EntityUid>();
            var allQuery = entMan.AllEntityQueryEnumerator<T1, T2>();
            while (allQuery.MoveNext(out var uid, out var one, out var two))
            {
                all.Add(uid);
                CheckOwn(uid, one);
                CheckOwn(uid, two);
            }

            CheckFound(expected, found, all);
        }

        void CheckThree<T1, T2, T3>(HashSet<EntityUid> expected)
            where T1 : IComponent
            where T2 : IComponent
            where T3 : IComponent
        {
            var found = new List<EntityUid>();
            var query = entMan.EntityQueryEnumerator<T1, T2, T3>();
            while (query.MoveNext(out var uid, out var one, out var two, out var three))
            {
                found.Add(uid);
                CheckOwn(uid, one);
                CheckOwn(uid, two);
                CheckOwn(uid, three);
            }

            var all = new List<EntityUid>();
            var allQuery = entMan.AllEntityQueryEnumerator<T1, T2, T3>();
            while (allQuery.MoveNext(out var uid, out var one, out var two, out var three))
            {
                all.Add(uid);
                CheckOwn(uid, one);
                CheckOwn(uid, two);
                CheckOwn(uid, three);
            }

            CheckFound(expected, found, all);
        }

        void CheckFour<T1, T2, T3, T4>(HashSet<EntityUid> expected)
            where T1 : IComponent
            where T2 : IComponent
            where T3 : IComponent
            where T4 : IComponent
        {
            var found = new List<EntityUid>();
            var query = entMan.EntityQueryEnumerator<T1, T2, T3, T4>();
            while (query.MoveNext(out var uid, out var one, out var two, out var three, out var four))
            {
                found.Add(uid);
                CheckOwn(uid, one);
                CheckOwn(uid, two);
                CheckOwn(uid, three);
                CheckOwn(uid, four);
            }

            var all = new List<EntityUid>();
            var allQuery = entMan.AllEntityQueryEnumerator<T1, T2, T3, T4>();
            while (allQuery.MoveNext(out var uid, out var one, out var two, out var three, out var four))
            {
                all.Add(uid);
                CheckOwn(uid, one);
                CheckOwn(uid, two);
                CheckOwn(uid, three);
                CheckOwn(uid, four);
            }

            CheckFound(expected, found, all);
        }

        void CheckOwn<T>(EntityUid uid, T comp) where T : IComponent
        {
            Assert.That(comp, Is.SameAs(entMan.GetComponent<T>(uid)));
        }

        void CheckFound(HashSet<EntityUid> expected, List<EntityUid> found, List<EntityUid> all)
        {
            Assert.That(all, Is.Unique);
            Assert.That(expected.SetEquals(all), "the loop over every entity found the wrong ones");
            Assert.That(found, Is.Unique);
            Assert.That(expected.Where(uid => !entMan.IsPaused(uid)).ToHashSet().SetEquals(found),
                "the loop that skips paused entities found the wrong ones");
        }
    }

    [RegisterComponent]
    public sealed partial class EntityQueryTestsAComponent : Component;

    [RegisterComponent]
    public sealed partial class EntityQueryTestsBComponent : Component;
}
