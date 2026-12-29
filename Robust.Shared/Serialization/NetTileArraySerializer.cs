using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using JetBrains.Annotations;
using NetSerializer;
using Robust.Shared.Map;

namespace Robust.Shared.Serialization;

/// <summary>
/// Lupine: writes the tiles of a map chunk in blocks instead of field by field. A client that joins gets every map with
/// all of its tiles, millions of them, in one state that the whole tick waits for. The bytes are NetSerializer's own.
/// Only the server uses it.
/// </summary>
internal sealed class NetTileArraySerializer : IStaticTypeSerializer
{
    /// <summary>Three bytes and a 32-bit number in groups of seven bits.</summary>
    private const int MaxTileBytes = 3 + 5;

    /// <summary>Three bytes and a number that takes at least one.</summary>
    private const int MinTileBytes = 3 + 1;

    /// <summary>Tiles accepted from a stream that can't say how much is left in it.</summary>
    private const int MaxUncheckedTiles = 1 << 20;

    public bool Handles(Type type)
    {
        return type == typeof(Tile[]);
    }

    public IEnumerable<Type> GetSubtypes(Type type)
    {
        // The same types in the same order as NetSerializer's own array serializer, since type ids are given out in
        // that order.
        return [typeof(uint), typeof(Tile)];
    }

    public MethodInfo GetStaticWriter(Type type)
    {
        return typeof(NetTileArraySerializer).GetMethod(nameof(Write), BindingFlags.Static | BindingFlags.Public)!;
    }

    public MethodInfo GetStaticReader(Type type)
    {
        return typeof(NetTileArraySerializer).GetMethod(nameof(Read), BindingFlags.Static | BindingFlags.Public)!;
    }

    [UsedImplicitly]
    public static void Write(Stream stream, Tile[]? value)
    {
        if (value == null)
        {
            Primitives.WritePrimitive(stream, (uint) 0);
            return;
        }

        Primitives.WritePrimitive(stream, (uint) value.Length + 1);

        Span<byte> buffer = stackalloc byte[1024];
        var used = 0;
        foreach (ref readonly var tile in value.AsSpan())
        {
            if (used > buffer.Length - MaxTileBytes)
            {
                stream.Write(buffer[..used]);
                used = 0;
            }

            // NetSerializer goes through a type's fields by name.
            buffer[used++] = tile.Flags;
            buffer[used++] = tile.RotationMirroring;

            var id = (uint) ((tile.TypeId << 1) ^ (tile.TypeId >> 31));
            for (; id >= 0x80u; id >>= 7)
            {
                buffer[used++] = (byte) (id | 0x80u);
            }

            buffer[used++] = (byte) id;
            buffer[used++] = tile.Variant;
        }

        stream.Write(buffer[..used]);
    }

    [UsedImplicitly]
    public static void Read(Stream stream, out Tile[]? value)
    {
        Primitives.ReadPrimitive(stream, out uint length);
        if (length == 0)
        {
            value = null;
            return;
        }

        length--;

        // Before anything is allocated for it.
        var most = stream.CanSeek ? (stream.Length - stream.Position) / MinTileBytes : MaxUncheckedTiles;
        if (length > most)
            throw new InvalidDataException($"{length} tiles don't fit what is left of the data");

        value = new Tile[length];
        for (var i = 0; i < value.Length; i++)
        {
            Primitives.ReadPrimitive(stream, out byte flags);
            Primitives.ReadPrimitive(stream, out byte rotationMirroring);
            Primitives.ReadPrimitive(stream, out int typeId);
            Primitives.ReadPrimitive(stream, out byte variant);
            value[i] = new Tile(typeId, flags, variant, rotationMirroring);
        }
    }
}
