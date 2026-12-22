using System.Collections;
using System.Text;
using NetSerializer;
using NUnit.Framework;
using Robust.Shared.Serialization;

namespace Robust.Shared.Tests.Serialization;

[Parallelizable(ParallelScope.All)]
[TestFixture, TestOf(typeof(NetBitArraySerializer))]
internal sealed class NetSerializerBitArrayTest
{
    // Test that BitArray serialization matches the behavior before .NET 10
    // This test can be removed in future RT versions.

    [Test]
    [TestCase("little creature, have you ever heard about gay people?",
        "AgAP2KWjxw7YlYOyDOSVi8YO6smrxgXAoIvmDsqByfcN6oGp5g7KyYOCDcqFk8cMwIST9g3q0YPyDMLlg4IOyr2Dxw3K/QHgBg==")]
    [TestCase("", "AgABAA==")]
    public void Test(string testData, string expected)
    {
        var bitData = Encoding.UTF8.GetBytes(testData);
        var bitArray = new BitArray(bitData);

        var serializer = new Serializer([typeof(BitArray)],
            new Settings
            {
                CustomTypeSerializers = [new NetBitArraySerializer()]
            });

        var stream = new MemoryStream();
        serializer.Serialize(stream, bitArray);

        var base64 = Convert.ToBase64String(stream.ToArray());

        TestContext.Out.WriteLine(base64);

        Assert.That(base64, Is.EqualTo(expected));

        stream.Position = 0;
        var newBitArray = (BitArray)serializer.Deserialize(stream);

        Assert.That(newBitArray, Is.EquivalentTo(bitArray));
    }

    [Test]
    public void Unset()
    {
        var bitArray = new BitArray(16);

        var serializer = new Serializer([typeof(BitArray)],
            new Settings
            {
                CustomTypeSerializers = [new NetBitArraySerializer()]
            });

        var stream = new MemoryStream();
        serializer.Serialize(stream, bitArray);

        var base64 = Convert.ToBase64String(stream.ToArray());

        TestContext.Out.WriteLine(base64);

        Assert.That(base64, Is.EqualTo("AgACACA="));

        stream.Position = 0;
        var newBitArray = (BitArray)serializer.Deserialize(stream);

        Assert.That(newBitArray, Is.EquivalentTo(bitArray));
    }

    /// <summary>
    /// Lupine: a length that doesn't fit the array it came with is refused before anything is allocated for it.
    /// </summary>
    [Test]
    [TestCase(1, 33)]
    [TestCase(1, -1)]
    [TestCase(0, 1)]
    [TestCase(null, 0)]
    public void LengthMustFitTheArray(int? ints, int length)
    {
        Assert.That(() => Read(ints, length), Throws.InstanceOf<InvalidDataException>());
    }

    [Test]
    [TestCase(1, 32)]
    [TestCase(1, 1)]
    [TestCase(0, 0)]
    [TestCase(4, 1)] // Arrays longer than they need to be are fine, .NET 9 could send them.
    public void LengthWithinTheArrayIsRead(int ints, int length)
    {
        Assert.That(Read(ints, length), Has.Count.EqualTo(length));
    }

    private static BitArray Read(int? ints, int length)
    {
        var serializer = new Serializer([typeof(BitArray)],
            new Settings
            {
                CustomTypeSerializers = [new NetBitArraySerializer()]
            });

        // _version, m_array, m_length, as NetBitArraySerializer writes them.
        var stream = new MemoryStream();
        serializer.SerializeDirect(stream, 0);
        serializer.SerializeDirect(stream, ints == null ? null : new int[ints.Value]);
        serializer.SerializeDirect(stream, length);

        stream.Position = 0;
        serializer.DeserializeDirect<BitArray>(stream, out var value);
        return value;
    }

    [Test]
    public void TestClass()
    {
        var obj = new FooBar
        {
            Real = 0x3005,
            Heck = "omg",
            Wawa = new BitArray("I miss my wife"u8.ToArray())
        };

        var serializer = new Serializer([typeof(BitArray), typeof(FooBar)],
            new Settings
            {
                CustomTypeSerializers = [new NetBitArraySerializer()]
            });

        var stream = new MemoryStream();
        serializer.Serialize(stream, obj);

        var base64 = Convert.ToBase64String(stream.ToArray());

        TestContext.Out.WriteLine(base64);

        Assert.That(base64, Is.EqualTo("AgQDb21nisABAwAFkoHplg3mzYPSDfKBuZcNzJUD4AE="));

        stream.Position = 0;
        var newObject = (FooBar)serializer.Deserialize(stream);

        Assert.Multiple(() =>
        {
            Assert.That(newObject.Real, Is.EqualTo(obj.Real));
            Assert.That(newObject.Heck, Is.EqualTo(obj.Heck));
            Assert.That(newObject.Wawa, Is.EquivalentTo(obj.Wawa));
        });
    }

    [Serializable]
    private sealed class FooBar
    {
        public required int Real;
        public required string Heck;
        public required BitArray Wawa;
    }
}
