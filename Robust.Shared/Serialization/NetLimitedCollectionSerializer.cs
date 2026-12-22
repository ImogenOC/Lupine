using System;
using System.Collections.Generic;
using System.Collections.Immutable;
using System.IO;
using System.Linq;
using System.Reflection;
using NetSerializer;

namespace Robust.Shared.Serialization;

/// <summary>
/// Lupine: replaces NetSerializer's handling of hash sets and dictionaries for data from clients. Whoever picks the keys
/// could have them all land in one bucket, and filling the collection then takes time that grows with the square of their
/// number. So plain keys are hashed with <see cref="SeededComparer{T}"/>, and for the rest there is a limit on how many.
/// The bytes, and the keys and values that are read, are the same.
/// </summary>
internal sealed class NetLimitedCollectionSerializer : IStaticTypeSerializer
{
    /// <summary>
    /// Keys one set or dictionary may have. The largest that clients send are lists of what is on screen or in a
    /// profile, some hundreds long.
    /// </summary>
    public const int MaxKeys = 4096;

    public bool Handles(Type type)
    {
        if (!type.IsGenericType)
            return false;

        var definition = type.GetGenericTypeDefinition();
        return definition == typeof(HashSet<>)
               || definition == typeof(ImmutableHashSet<>)
               || definition == typeof(Dictionary<,>)
               || definition == typeof(ImmutableDictionary<,>);
    }

    public IEnumerable<Type> GetSubtypes(Type type)
    {
        // The same types in the same order as NetSerializer's own, since type ids are given out in that order.
        var args = type.GetGenericArguments();
        return args.Length == 1
            ? [typeof(uint), args[0].MakeArrayType()]
            : [typeof(KeyValuePair<,>).MakeGenericType(args).MakeArrayType()];
    }

    public MethodInfo GetStaticWriter(Type type)
    {
        return GetMethod(type, "Write");
    }

    public MethodInfo GetStaticReader(Type type)
    {
        return GetMethod(type, "Read");
    }

    private static MethodInfo GetMethod(Type type, string prefix)
    {
        // Generic type names end in the number of their parameters, as in HashSet`1.
        var name = prefix + type.Name[..type.Name.IndexOf('`')];
        return typeof(NetLimitedCollectionSerializer)
            .GetMethod(name, BindingFlags.Static | BindingFlags.Public)!
            .MakeGenericMethod(type.GetGenericArguments());
    }

    public static void WriteHashSet<T>(Serializer serializer, Stream stream, HashSet<T>? value)
    {
        serializer.Serialize(stream, value?.ToArray());
    }

    public static void WriteImmutableHashSet<T>(Serializer serializer, Stream stream, ImmutableHashSet<T>? value)
    {
        serializer.Serialize(stream, value?.ToArray());
    }

    public static void WriteDictionary<TKey, TValue>(
        Serializer serializer,
        Stream stream,
        Dictionary<TKey, TValue>? value) where TKey : notnull
    {
        serializer.Serialize(stream, value?.ToArray());
    }

    public static void WriteImmutableDictionary<TKey, TValue>(
        Serializer serializer,
        Stream stream,
        ImmutableDictionary<TKey, TValue>? value) where TKey : notnull
    {
        serializer.Serialize(stream, value?.ToArray());
    }

    public static void ReadHashSet<T>(Serializer serializer, Stream stream, out HashSet<T>? value)
    {
        value = ReadKeys<T>(serializer, stream) is { } keys ? new HashSet<T>(keys, SeededComparer<T>.Instance) : null;
    }

    public static void ReadImmutableHashSet<T>(Serializer serializer, Stream stream, out ImmutableHashSet<T>? value)
    {
        ReadHashSet<T>(serializer, stream, out var set);
        value = set?.ToImmutableHashSet(SeededComparer<T>.Instance);
    }

    public static void ReadDictionary<TKey, TValue>(
        Serializer serializer,
        Stream stream,
        out Dictionary<TKey, TValue>? value) where TKey : notnull
    {
        value = null;
        if (ReadKeys<KeyValuePair<TKey, TValue>>(serializer, stream) is not { } pairs)
            return;

        try
        {
            value = new Dictionary<TKey, TValue>(pairs, SeededComparer<TKey>.Instance);
        }
        catch (ArgumentException e)
        {
            // A key that is null or there twice.
            throw new InvalidDataException("Invalid dictionary contents", e);
        }
    }

    public static void ReadImmutableDictionary<TKey, TValue>(
        Serializer serializer,
        Stream stream,
        out ImmutableDictionary<TKey, TValue>? value) where TKey : notnull
    {
        ReadDictionary<TKey, TValue>(serializer, stream, out var dictionary);
        value = dictionary?.ToImmutableDictionary(SeededComparer<TKey>.Instance);
    }

    private static T[]? ReadKeys<T>(Serializer serializer, Stream stream)
    {
        var read = serializer.Deserialize(stream);
        if (read == null)
            return null;

        if (read is not T[] keys)
            throw new InvalidDataException($"Expected {typeof(T[])}, got {read.GetType()}");

        if (keys.Length > MaxKeys)
            throw new InvalidDataException($"A collection of {keys.Length} keys is over the limit of {MaxKeys}");

        return keys;
    }
}
