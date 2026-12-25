using Lidgren.Network;
using NUnit.Framework;
using Robust.Shared.Network;

namespace Robust.Shared.Tests.Networking;

/// <summary>
/// Lupine: reading the marker behind a login message, whatever is there instead of it.
/// </summary>
[TestFixture]
[TestOf(typeof(LupineHandshake))]
internal sealed class LupineMarkerTest
{
    [Test]
    public void VersionIsCompiledIn()
    {
        Assert.Multiple(() =>
        {
            Assert.That(LupineVersion.Build, Does.Match(@"^lupine-\d+\.\d+\.\d+\S*-\d+$"));
            Assert.That(LupineVersion.Protocol, Is.GreaterThanOrEqualTo(LupineVersion.MinProtocol));
            Assert.That(LupineVersion.MinProtocol, Is.GreaterThan(0));
        });
    }

    [Test]
    public void ProtocolsMustOverlap()
    {
        var protocol = LupineVersion.Protocol;
        var oldest = LupineVersion.MinProtocol;
        Assert.Multiple(() =>
        {
            Assert.That(LupineVersion.IsCompatible(protocol, oldest), Is.True);
            Assert.That(LupineVersion.IsCompatible((ushort) (protocol + 1), protocol), Is.True);
            Assert.That(LupineVersion.IsCompatible((ushort) (protocol + 1), (ushort) (protocol + 1)), Is.False);
            Assert.That(LupineVersion.IsCompatible((ushort) (oldest - 1), 0), Is.False);
        });
    }

    [Test]
    [TestCase(0)]
    [TestCase(LupineHandshake.LoginSuccessPadding)]
    public void OwnMarkerIsRead(int padding)
    {
        var buffer = AfterLoginMessage(new byte[padding]);
        LupineHandshake.Write(buffer);

        Assert.That(LupineHandshake.TryRead(buffer, padding, out var marker), Is.True);
        Assert.That(marker, Is.EqualTo(
            new LupineHandshake.Marker(LupineVersion.Protocol, LupineVersion.MinProtocol, LupineVersion.Build)));
    }

    [Test]
    public void NothingBehindTheMessageIsNoMarker()
    {
        Assert.That(LupineHandshake.TryRead(AfterLoginMessage([]), 0, out _), Is.False);
        Assert.That(LupineHandshake.TryRead(new NetBuffer(), 0, out _), Is.False);
    }

    [Test]
    public void AnUnmarkedLoginSuccessIsNoMarker()
    {
        var buffer = AfterLoginMessage(new byte[LupineHandshake.LoginSuccessPadding]);
        Assert.That(LupineHandshake.TryRead(buffer, LupineHandshake.LoginSuccessPadding, out _), Is.False);
    }

    [Test]
    public void FieldsAddedLaterAreSkipped()
    {
        var bytes = LupineHandshake.Create(3, 2, "lupine-test").Concat(new byte[] { 1, 2, 3 }).ToArray();
        bytes[4] += 3;

        Assert.That(LupineHandshake.TryRead(AfterLoginMessage(bytes), 0, out var marker), Is.True);
        Assert.That(marker, Is.EqualTo(new LupineHandshake.Marker(3, 2, "lupine-test")));
    }

    [Test]
    public void EveryTruncatedMarkerIsRefused()
    {
        var bytes = LupineHandshake.Create(1, 1, "lupine-test");
        for (var length = 0; length < bytes.Length; length++)
        {
            Assert.That(LupineHandshake.TryRead(AfterLoginMessage(bytes[..length]), 0, out _), Is.False, $"{length} bytes");
        }
    }

    [Test]
    public void ABuildNameLongerThanTheMarkerIsRefused()
    {
        var bytes = LupineHandshake.Create(1, 1, "lupine-test");
        bytes[9]++;
        // Bytes behind the marker aren't part of it.
        Assert.That(LupineHandshake.TryRead(AfterLoginMessage(bytes.Concat(new byte[50]).ToArray()), 0, out _), Is.False);
    }

    [Test]
    public void GarbageNeverThrowsOrReadsPastTheEnd()
    {
        var random = new System.Random(1234);
        for (var i = 0; i < 20000; i++)
        {
            var bytes = new byte[random.Next(0, 80)];
            random.NextBytes(bytes);
            // Half of them get past the first check.
            if (i % 2 == 0 && bytes.Length >= 4)
                "LUPN"u8.CopyTo(bytes);

            var buffer = AfterLoginMessage(bytes);
            Assert.DoesNotThrow(() => LupineHandshake.TryRead(buffer, 0, out _));
            Assert.That(buffer.Position, Is.LessThanOrEqualTo((buffer.LengthBits + 7) / 8 * 8));
        }
    }

    /// <summary>A message whose last field was one bit, as in the encryption request, with something behind it.</summary>
    private static NetBuffer AfterLoginMessage(byte[] tail)
    {
        var buffer = new NetBuffer();
        buffer.Write(true);
        if (tail.Length > 0)
        {
            buffer.WritePadBits();
            buffer.Write(tail);
        }

        buffer.ReadBoolean();
        return buffer;
    }
}
