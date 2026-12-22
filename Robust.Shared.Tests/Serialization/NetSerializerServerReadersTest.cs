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
    ];

    private static readonly Serializer Client = new(Types, new Settings
    {
        CustomTypeSerializers = [new NetMathSerializer()],
    });

    private static readonly Serializer Server = new(Types, new Settings
    {
        CustomTypeSerializers = [new NetMathSerializer(true), new NetSafeFloatSerializer()],
    });

    private static readonly object[] Values =
    [
        new Vector2(1.5f, -3),
        Matrix3x2.CreateRotation(1),
    ];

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

    private static byte[] Write(Serializer serializer, object? value)
    {
        var stream = new MemoryStream();
        serializer.Serialize(stream, value);
        return stream.ToArray();
    }
}
