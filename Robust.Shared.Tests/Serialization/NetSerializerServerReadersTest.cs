using System.Collections;
using System.Collections.Immutable;
using System.Numerics;
using NetSerializer;
using NUnit.Framework;
using NUnit.Framework.Constraints;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;
using Robust.Shared.Network;
using Robust.Shared.Serialization;

namespace Robust.Shared.Tests.Serialization;

/// <summary>
/// Lupine: the server can read what clients send more strictly than they read what it sends. Both still have to agree
/// on the types and on every byte.
/// </summary>
[Parallelizable(ParallelScope.All)]
[TestFixture]
internal sealed class NetSerializerServerReadersTest
{
    private static readonly Type[] Types =
    [
        typeof(Vector2), typeof(Matrix3x2), typeof(float),
        typeof(HashSet<int>), typeof(HashSet<string>), typeof(ImmutableHashSet<short>), typeof(Holder),
        typeof(Dictionary<int, string>), typeof(ImmutableDictionary<string, Dictionary<int, float>>),
    ];

    private static readonly Serializer Client = new(Types, new Settings
    {
        CustomTypeSerializers = [new NetMathSerializer()],
    });

    private static readonly Serializer Server = new(Types, new Settings
    {
        CustomTypeSerializers = [new NetMathSerializer(true), new NetSafeFloatSerializer(), new NetLimitedCollectionSerializer()],
    });

    private static readonly object[] Values =
    [
        new Vector2(1.5f, -3),
        Matrix3x2.CreateRotation(1),
        new HashSet<int> { 3, 1, 2 },
        new HashSet<string>(),
        ImmutableHashSet.Create<short>(5, 6),
        new Dictionary<int, string> { { 1, "a" }, { -7, "b" } },
        ImmutableDictionary<string, Dictionary<int, float>>.Empty
            .Add("a", new Dictionary<int, float> { { 1, 2.5f } })
            .Add("b", new Dictionary<int, float>()),
    ];

    [Serializable]
    private sealed class Holder
    {
        public HashSet<int>? Set;
        public Dictionary<int, string>? Map;
    }

    [Test]
    public void TypesHashIsTheSame()
    {
        Assert.That(Server.GetSHA256(), Is.EqualTo(Client.GetSHA256()));
    }

    [Test]
    [TestCaseSource(nameof(Values))]
    public void BytesAreTheSame(object value)
    {
        var sent = Write(Client, value);
        Assert.That(Write(Server, value), Is.EqualTo(sent));
        // Immutable sets go through their keys by hash, so with another seed the order is another one.
        var same = value is IEnumerable values ? Is.EquivalentTo(values) : (IResolveConstraint) Is.EqualTo(value);
        Assert.That(Server.Deserialize(new MemoryStream(sent)), same);
        Assert.That(Client.Deserialize(new MemoryStream(sent)), same);
    }

    [Test]
    public void NullCollectionsAreRead()
    {
        var read = (Holder) Server.Deserialize(new MemoryStream(Write(Client, new Holder())));
        Assert.That(read.Set, Is.Null);
        Assert.That(read.Map, Is.Null);
    }

    [Test]
    public void CollectionsWithTooManyKeysAreRefused()
    {
        var keys = Enumerable.Range(0, NetLimitedCollectionSerializer.MaxKeys).ToHashSet();
        var set = new Holder { Set = keys };
        var map = new Holder { Map = keys.ToDictionary(k => k, _ => "") };
        Assert.That(((Holder) Read(set)).Set, Has.Count.EqualTo(keys.Count));
        Assert.That(((Holder) Read(map)).Map, Has.Count.EqualTo(keys.Count));

        set.Set.Add(-1);
        map.Map.Add(-1, "");
        Assert.That(() => Read(set), Throws.InstanceOf<InvalidDataException>());
        Assert.That(() => Read(map), Throws.InstanceOf<InvalidDataException>());
        Assert.That(() => Client.Deserialize(new MemoryStream(Write(Client, set))), Throws.Nothing);

        object Read(object value) => Server.Deserialize(new MemoryStream(Write(Client, value)));
    }

    /// <summary>Keys that all fall into one bucket with the usual hash are spread out.</summary>
    [Test]
    public void KeysAreSpread()
    {
        const int buckets = 5003;
        const int count = 2000;

        Assert.Multiple(() =>
        {
            Assert.That(Spread(i => i * buckets), Is.GreaterThan(count / 2));
            Assert.That(Spread(i => new NetEntity(i * buckets)), Is.GreaterThan(count / 2));
            Assert.That(Spread(i => (ByteEnum) i), Is.GreaterThan(200)); // It only has 256 values.
            Assert.That(Spread(i => ((long) i << 32) | (uint) i), Is.GreaterThan(count / 2));
            Assert.That(Spread(i => TimeSpan.FromTicks(((long) i << 32) | (uint) i)), Is.GreaterThan(count / 2));
            Assert.That(Spread(i => new Vector2i(i, i * 397)), Is.GreaterThan(count / 2));
            Assert.That(Spread(i => new NetUserId(new Guid(i, 0, 0, new byte[8]))), Is.GreaterThan(count / 2));
            Assert.That(Spread(i => new OwnHash(i * buckets)), Is.GreaterThan(count / 2));
        });
        Assert.That(SeededComparer<string>.Instance, Is.Null, "strings have a seed of their own");

        int Spread<T>(Func<int, T> key)
        {
            var comparer = SeededComparer<T>.Instance!;
            return Enumerable.Range(0, count)
                .Select(i => (uint) comparer.GetHashCode(key(i)!) % buckets)
                .Distinct()
                .Count();
        }
    }

    [Test]
    public void CollectionsReadWithASeedWorkAsUsual()
    {
        var set = (HashSet<int>) Server.Deserialize(new MemoryStream(Write(Client, new HashSet<int> { 1, 2, 3 })));
        Assert.That(set.Comparer, Is.SameAs(SeededComparer<int>.Instance));
        Assert.That(set.Contains(2));
        Assert.That(set.Add(2), Is.False);
        Assert.That(set.SetEquals(new HashSet<int> { 3, 2, 1 }));

        var map = (Dictionary<int, string>) Server.Deserialize(
            new MemoryStream(Write(Client, new Dictionary<int, string> { { 7, "a" } })));
        Assert.That(map.Comparer, Is.SameAs(SeededComparer<int>.Instance));
        Assert.That(map[7], Is.EqualTo("a"));
        Assert.That(new Dictionary<int, string>(map), Is.EqualTo(map));
    }

    private enum ByteEnum : byte;

    /// <summary>As many of a game's own keys do it.</summary>
    private readonly record struct OwnHash(int Value)
    {
        public override int GetHashCode() => Value;
    }

    private static byte[] Write(Serializer serializer, object? value)
    {
        var stream = new MemoryStream();
        serializer.Serialize(stream, value);
        return stream.ToArray();
    }
}
