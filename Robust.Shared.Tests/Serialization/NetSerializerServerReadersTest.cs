using System.Collections.Immutable;
using System.Numerics;
using NetSerializer;
using NUnit.Framework;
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
        Assert.That(Server.Deserialize(new MemoryStream(sent)), Is.EqualTo(value));
        Assert.That(Client.Deserialize(new MemoryStream(sent)), Is.EqualTo(value));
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

    private static byte[] Write(Serializer serializer, object? value)
    {
        var stream = new MemoryStream();
        serializer.Serialize(stream, value);
        return stream.ToArray();
    }
}
