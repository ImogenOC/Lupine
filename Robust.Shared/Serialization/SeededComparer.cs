using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Robust.Shared.Maths;
using Robust.Shared.Network;

namespace Robust.Shared.Serialization;

/// <summary>
/// Lupine: compares keys as usual but hashes them with a seed that is random for each process, for collections whose keys
/// somebody else picks. Numbers, entities and the like hash to themselves, so their buckets can be chosen.
/// </summary>
internal sealed class SeededComparer<T> : IEqualityComparer<T>
{
    /// <summary>The comparer for these keys, or null for strings, which .NET gives a seed already.</summary>
    public static readonly IEqualityComparer<T>? Instance = typeof(T) == typeof(string) ? null : new SeededComparer<T>();

    private SeededComparer()
    {
    }

    public bool Equals(T? x, T? y)
    {
        return EqualityComparer<T>.Default.Equals(x, y);
    }

    public int GetHashCode(T value)
    {
        // HashCode is where the seed comes from. The hash of a type longer than that can be the same for many values, which
        // no seed added afterwards can tell apart, so all of the value goes in for the ones that are used as keys.
        if (typeof(T) == typeof(long) || typeof(T) == typeof(ulong) || typeof(T) == typeof(TimeSpan))
            return Whole(Unsafe.As<T, long>(ref value));

        if (typeof(T) == typeof(Guid) || typeof(T) == typeof(NetUserId))
            return Whole(Unsafe.As<T, Guid>(ref value));

        if (typeof(T) == typeof(Vector2i))
            return Whole(Unsafe.As<T, Vector2i>(ref value));

        return HashCode.Combine(value);
    }

    private static int Whole<TValue>(TValue value) where TValue : unmanaged
    {
        var hash = new HashCode();
        hash.AddBytes(MemoryMarshal.AsBytes(new ReadOnlySpan<TValue>(in value)));
        return hash.ToHashCode();
    }
}
