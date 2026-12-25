using System;
using System.Buffers.Binary;
using System.Text;
using Lidgren.Network;

namespace Robust.Shared.Network;

/// <summary>
/// Lupine: the marker a server puts after its two login messages, so that a Lupine client knows what it is joining before
/// it uses the player's login token. An official client stops reading before the marker.
/// </summary>
/// <remarks>
/// Layout, from the next whole byte on: four fixed bytes, the length of the rest (one byte), protocol and oldest protocol
/// (two bytes each, little endian), the length of the build name (one byte), the build name in UTF-8. Something new goes
/// after the build name, where older clients skip it.
/// </remarks>
internal static class LupineHandshake
{
    /// <summary>The unused bytes <see cref="Messages.Handshake.MsgLoginSuccess"/> writes at its end and doesn't read.</summary>
    public const int LoginSuccessPadding = 100;

    public const string NotLupine =
        "This server doesn't run Lupine, so this client can't join it. You can join it with the official Space Station 14 launcher.";

    public const string OtherProtocol =
        "This server runs a version of Lupine that this client doesn't work with. Close the game and start it again from the launcher.";

    private const int HeaderLength = 5;
    private const int FixedLength = 5;

    private static readonly byte[] Magic = "LUPN"u8.ToArray();
    private static readonly byte[] OwnMarker = Create(LupineVersion.Protocol, LupineVersion.MinProtocol, LupineVersion.Build);

    public readonly record struct Marker(ushort Protocol, ushort MinProtocol, string Build);

    /// <summary>Appends this build's marker to a login message that is otherwise complete.</summary>
    public static void Write(NetBuffer buffer)
    {
        buffer.WritePadBits();
        buffer.Write(OwnMarker);
    }

    public static byte[] Create(ushort protocol, ushort minProtocol, string build)
    {
        var name = Encoding.UTF8.GetBytes(build);
        var marker = new byte[HeaderLength + FixedLength + name.Length];
        Magic.CopyTo(marker, 0);
        marker[4] = checked((byte) (FixedLength + name.Length));
        BinaryPrimitives.WriteUInt16LittleEndian(marker.AsSpan(5), protocol);
        BinaryPrimitives.WriteUInt16LittleEndian(marker.AsSpan(7), minProtocol);
        marker[9] = (byte) name.Length;
        name.CopyTo(marker, HeaderLength + FixedLength);
        return marker;
    }

    /// <summary>
    /// Reads the marker behind a login message that has just been read. Never reads past the end of the message, and
    /// returns false for anything that isn't a whole marker.
    /// </summary>
    /// <param name="buffer">The message, at the end of what its own type reads.</param>
    /// <param name="padding">Bytes between that and the marker.</param>
    /// <param name="marker">What the server says it is.</param>
    public static bool TryRead(NetBuffer buffer, int padding, out Marker marker)
    {
        marker = default;

        buffer.ReadPadBits();
        if (!HasBytes(buffer, padding + HeaderLength))
            return false;

        buffer.Position += padding * 8;

        Span<byte> header = stackalloc byte[HeaderLength];
        buffer.ReadBytes(header);
        if (!header[..4].SequenceEqual(Magic))
            return false;

        int length = header[4];
        if (length < FixedLength || !HasBytes(buffer, length))
            return false;

        Span<byte> data = stackalloc byte[length];
        buffer.ReadBytes(data);

        int nameLength = data[4];
        if (nameLength > length - FixedLength)
            return false;

        marker = new Marker(
            BinaryPrimitives.ReadUInt16LittleEndian(data),
            BinaryPrimitives.ReadUInt16LittleEndian(data[2..]),
            Encoding.UTF8.GetString(data.Slice(FixedLength, nameLength)));
        return true;
    }

    private static bool HasBytes(NetBuffer buffer, int count)
    {
        return buffer.LengthBits - buffer.Position >= count * 8L;
    }
}
