using NUnit.Framework;
using Robust.Shared.GameObjects;
using Robust.UnitTesting.Server;

namespace Robust.Shared.IntegrationTests.GameObjects;

/// <summary>
/// Lupine: <see cref="DenseComponentStore"/> holds what a dictionary would, and never reads outside its blocks.
/// </summary>
[TestFixture, TestOf(typeof(DenseComponentStore))]
internal sealed class DenseComponentStoreTest
{
    /// <summary>
    /// Random adds, removes and overwrites, against a dictionary. The ids move up as they do on a server, so blocks are
    /// filled, given up and never used again.
    /// </summary>
    [Test]
    public void HoldsWhatADictionaryWould()
    {
        var random = new System.Random(11);
        var store = new DenseComponentStore();
        var expected = new Dictionary<int, Component>();

        for (var step = 0; step < 40_000; step++)
        {
            var id = step / 10 + random.Next(600);
            if (random.Next(5) < 2)
            {
                var comp = new MetaDataComponent();
                store.Add(id, comp);
                expected[id] = comp;
            }
            else
            {
                store.Remove(id);
                expected.Remove(id);
            }

            if (step % 4_000 == 0)
                Check();
        }

        Check();
        Assert.That(expected, Is.Not.Empty);

        store.Clear();
        expected.Clear();
        Check();

        // It can be used again.
        var again = new MetaDataComponent();
        store.Add(300, again);
        expected.Add(300, again);
        Check();
        return;

        void Check()
        {
            for (var id = -300; id < 6_000; id++)
            {
                var wanted = expected.GetValueOrDefault(id);
                var got = store.Get(id);
                if (!ReferenceEquals(got, wanted))
                    Assert.Fail($"id {id}: got {got}, wanted {wanted}");
            }
        }
    }

    [Test]
    public void SkipsDeletedComponentsUnlessAsked()
    {
        var store = new DenseComponentStore();
        var comp = new MetaDataComponent();
        store.Add(5, comp);
        Assert.That(store.TryGet<MetaDataComponent>(5, out var found) && ReferenceEquals(found, comp));

        comp.LifeStage = ComponentLifeStage.Deleted;
        Assert.Multiple(() =>
        {
            Assert.That(store.TryGet<MetaDataComponent>(5, out _), Is.False);
            Assert.That(store.TryGetEvenDeleted<MetaDataComponent>(5, out var deleted) && ReferenceEquals(deleted, comp));
            Assert.That(store.TryGetEvenDeleted<MetaDataComponent>(6, out _), Is.False);
        });
    }

    /// <summary>
    /// Looking up an entity that is gone, or never was, finds nothing, wherever its id lies.
    /// </summary>
    [Test]
    public void MissingEntitiesHaveNoTransform()
    {
        var entMan = RobustServerSimulation.NewSimulation().InitializeInstance().Resolve<IEntityManager>();
        var gone = new List<EntityUid>();
        for (var i = 0; i < 1_000; i++)
        {
            gone.Add(entMan.SpawnEntity(null, Robust.Shared.Map.MapCoordinates.Nullspace));
        }

        foreach (var uid in gone)
        {
            entMan.DeleteEntity(uid);
        }

        var query = entMan.GetEntityQuery<TransformComponent>();
        gone.AddRange([EntityUid.Invalid, new EntityUid(-5), new EntityUid(5_000_000), new EntityUid(int.MaxValue)]);
        foreach (var uid in gone)
        {
            Assert.That(entMan.HasComponent<TransformComponent>(uid), Is.False);
            Assert.That(entMan.TryGetComponent<TransformComponent>(uid, out _), Is.False);
            Assert.That(entMan.GetComponent<TransformComponent>(uid), Is.Null);
            Assert.That(query.HasComp(uid), Is.False);
            Assert.That(query.TryComp(uid, out _), Is.False);
            Assert.That(query.CompOrNull(uid), Is.Null);
            Assert.That(query.GetComponent(uid), Is.Null);
        }
    }
}
