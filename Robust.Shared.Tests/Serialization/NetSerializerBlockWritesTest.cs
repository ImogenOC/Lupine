using NetSerializer;
using NUnit.Framework;
using Robust.Shared.GameStates;
using Robust.Shared.Map;
using Robust.Shared.Maths;
using Robust.Shared.Serialization;

namespace Robust.Shared.Tests.Serialization;

/// <summary>
/// Lupine: the server writes tiles, and everything else it sends, in blocks. An official client reads them with
/// NetSerializer's own readers, so the types and every byte have to be the same.
/// </summary>
[Parallelizable(ParallelScope.All)]
[TestFixture]
[TestOf(typeof(NetTileArraySerializer))]
[TestOf(typeof(NetWriteBuffer))]
internal sealed class NetSerializerBlockWritesTest
{
    private static readonly Type[] Types = [typeof(Dictionary<Vector2i, ChunkDatum>), typeof(Tile[]), typeof(string)];

    private static readonly Serializer Client = new(Types, new Settings());

    private static readonly Serializer Server = new(Types, new Settings
    {
        CustomTypeSerializers = [new NetTileArraySerializer()],
    });

    [Test]
    public void TypesHashIsTheSame()
    {
        Assert.That(Server.GetSHA256(), Is.EqualTo(Client.GetSHA256()));
    }

    [Test]
    [TestCase(0)]
    [TestCase(1)]
    [TestCase(127)]
    [TestCase(128)]
    [TestCase(256)]
    [TestCase(5000)]
    public void TilesAreTheSame(int count)
    {
        var tiles = RandomTiles(new System.Random(count), count);
        var sent = Write(Client, tiles);

        Assert.That(Write(Server, tiles), Is.EqualTo(sent));
        Assert.That(Client.Deserialize(new MemoryStream(sent)), Is.EqualTo(tiles));
        Assert.That(Server.Deserialize(new MemoryStream(sent)), Is.EqualTo(tiles));
    }

    [Test]
    public void ExtremeTileIdsAreTheSame()
    {
        Tile[] tiles =
        [
            new(0), new(1), new(-1), new(63), new(64), new(-64), new(-65), new(8191), new(8192),
            new(int.MaxValue, 255, 255, 255), new(int.MinValue, 128, 127, 7),
        ];

        Assert.That(Write(Server, tiles), Is.EqualTo(Write(Client, tiles)));
        Assert.That(Server.Deserialize(new MemoryStream(Write(Client, tiles))), Is.EqualTo(tiles));
    }

    [Test]
    public void ChunksAreTheSame()
    {
        var random = new System.Random(1229);
        var chunks = new Dictionary<Vector2i, ChunkDatum>
        {
            [new Vector2i(-3, 700)] = ChunkDatum.Empty,
        };

        for (var i = 0; i < 20; i++)
        {
            chunks[new Vector2i(i, -i)] = ChunkDatum.CreateModified(
                RandomTiles(random, 256),
                i % 2 == 0 ? new HashSet<string>() : new HashSet<string> { $"grid_chunk-{i}" },
                new Box2i(0, 0, i, 16));
        }

        var sent = Write(Client, chunks);
        Assert.That(Write(Server, chunks), Is.EqualTo(sent));

        var read = (Dictionary<Vector2i, ChunkDatum>) Client.Deserialize(new MemoryStream(Write(Server, chunks)));
        Assert.That(read, Has.Count.EqualTo(chunks.Count));
        foreach (var (index, chunk) in chunks)
        {
            Assert.That(read[index].TileData, Is.EqualTo(chunk.TileData));
            Assert.That(read[index].Fixtures, Is.EqualTo(chunk.Fixtures));
            Assert.That(read[index].CachedBounds, Is.EqualTo(chunk.CachedBounds));
        }
    }

    [Test]
    public void MoreTilesThanThereIsDataAreRefused()
    {
        var sent = Write(Client, RandomTiles(new System.Random(1), 100));
        var cut = sent[..(sent.Length / 4)];
        Assert.That(() => Server.Deserialize(new MemoryStream(cut)), Throws.InstanceOf<InvalidDataException>());
    }

    [Test]
    public void BufferKeepsEveryByteInOrder()
    {
        var random = new System.Random(1229);
        var direct = new MemoryStream();
        var target = new MemoryStream();
        var buffer = NetWriteBuffer.Rent(target);

        for (var i = 0; i < 20_000; i++)
        {
            if (i % 5 != 0)
            {
                direct.WriteByte((byte) i);
                buffer.WriteByte((byte) i);
                continue;
            }

            // Now and then more than fits.
            var bytes = new byte[random.Next(i % 1000 == 0 ? 3 * NetWriteBuffer.Size : 40)];
            random.NextBytes(bytes);
            direct.Write(bytes);
            buffer.Write(bytes);
        }

        buffer.Flush();
        buffer.Release();
        Assert.That(target.ToArray(), Is.EqualTo(direct.ToArray()));
    }

    /// <summary>What a write that threw left behind doesn't end up in the next one.</summary>
    [Test]
    public void ReleasedBufferIsEmpty()
    {
        var buffer = NetWriteBuffer.Rent(new MemoryStream());
        buffer.WriteByte(1);
        buffer.Release();

        var target = new MemoryStream();
        var next = NetWriteBuffer.Rent(target);
        var nested = NetWriteBuffer.Rent(new MemoryStream());
        Assert.That(next, Is.SameAs(buffer));
        Assert.That(nested, Is.Not.SameAs(next), "a nested write needs a buffer of its own");
        nested.Release();

        next.WriteByte(2);
        next.Flush();
        next.Release();
        Assert.That(target.ToArray(), Is.EqualTo(new byte[] { 2 }));
    }

    private static Tile[] RandomTiles(System.Random random, int count)
    {
        var tiles = new Tile[count];
        for (var i = 0; i < count; i++)
        {
            tiles[i] = new Tile(random.Next(5000), (byte) random.Next(3), (byte) random.Next(256), (byte) random.Next(8));
        }

        return tiles;
    }

    private static byte[] Write(Serializer serializer, object value)
    {
        var stream = new MemoryStream();
        serializer.Serialize(stream, value);
        return stream.ToArray();
    }
}
