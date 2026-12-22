using System;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using Robust.Shared.GameObjects;
using Robust.Shared.Maths;

namespace Robust.Shared.Serialization;

/// <summary>
/// Lupine: compares keys as usual but hashes them with a seed that is random for each process, for collections whose keys
/// somebody else picks. Numbers and entities hash to themselves, so their buckets can be chosen; strings are seeded by
/// .NET already.
/// </summary>
internal sealed class SeededComparer<T> : IEqualityComparer<T>
{
    /// <summary>The comparer for these keys, or null if they keep the default one.</summary>
    public static readonly IEqualityComparer<T>? Instance = IsPlain() ? new SeededComparer<T>() : null;

    private SeededComparer()
    {
    }

    private static bool IsPlain()
    {
        var type = typeof(T);
        return type.IsEnum
               || type.IsPrimitive
               || type == typeof(NetEntity)
               || type == typeof(Vector2i);
    }

    public bool Equals(T? x, T? y)
    {
        return EqualityComparer<T>.Default.Equals(x, y);
    }

    public int GetHashCode(T value)
    {
        // HashCode is where the seed comes from. These are longer than a hash, so theirs could be made equal; mix all of
        // the value instead.
        if (typeof(T) == typeof(long) || typeof(T) == typeof(ulong))
        {
            var whole = Unsafe.As<T, long>(ref value);
            return HashCode.Combine((int) whole, (int) (whole >> 32));
        }

        if (typeof(T) == typeof(Vector2i))
        {
            var vector = Unsafe.As<T, Vector2i>(ref value);
            return HashCode.Combine(vector.X, vector.Y);
        }

        return HashCode.Combine(value);
    }
}
