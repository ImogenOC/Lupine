using System;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.CompilerServices;
using System.Threading;
using Robust.Shared.Utility;

namespace Robust.Shared.GameObjects;

/// <summary>
/// Lupine: the components of one <see cref="DenseComponentAttribute"/> type, by entity id. Most systems read transforms
/// and metadata through this all the time, so a read is two array loads and a null check.
/// </summary>
/// <remarks>
/// Ids are split into blocks, and a block is given up with its last component, since ids only go up. Only the main
/// thread may write. A read on another thread meanwhile sees the component or nothing.
/// </remarks>
public sealed class DenseComponentStore
{
    private const int BlockShift = 8;
    private const int BlockSize = 1 << BlockShift;
    private const int BlockMask = BlockSize - 1;

    /// <summary>
    /// Stands in for every block without components, so a read doesn't have to check for one. Never written to.
    /// </summary>
    private static readonly Component?[] EmptyBlock = new Component?[BlockSize];

    private Component?[][] _blocks = [];

    /// <summary>
    /// How many components each block has.
    /// </summary>
    private int[] _counts = [];

    internal DenseComponentStore()
    {
    }

    /// <summary>
    /// Gets an entity's component, deleted or not, or null.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal Component? Get(int id)
    {
        var blocks = _blocks;
        var block = (uint) id >> BlockShift;
        return block < (uint) blocks.Length ? blocks[block][id & BlockMask] : null;
    }

    /// <inheritdoc cref="Get(int)"/>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal T? Get<T>(int id) where T : IComponent?
    {
        return As<T>(Get(id));
    }

    /// <summary>
    /// Gets an entity's component unless it is deleted.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGet<T>(int id, [NotNullWhen(true)] out T? comp) where T : IComponent?
    {
        var found = Get(id);
        if (found == null || found.Deleted)
        {
            comp = default;
            return false;
        }

        comp = As<T>(found)!;
        return true;
    }

    /// <summary>
    /// Gets an entity's component, deleted or not.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    internal bool TryGetEvenDeleted<T>(int id, [NotNullWhen(true)] out T? comp) where T : IComponent?
    {
        var found = Get(id);
        comp = As<T>(found);
        return found != null;
    }

    internal void Add(int id, Component comp)
    {
        var block = id >> BlockShift;
        if (block >= _blocks.Length)
            Grow(block + 1);

        if (_blocks[block] == EmptyBlock)
            _blocks[block] = new Component?[BlockSize];

        ref var slot = ref _blocks[block][id & BlockMask];
        if (slot == null)
            _counts[block]++;

        slot = comp;
    }

    internal void Remove(int id)
    {
        if (Get(id) == null)
            return;

        var block = id >> BlockShift;
        _blocks[block][id & BlockMask] = null;
        if (--_counts[block] == 0)
            _blocks[block] = EmptyBlock;
    }

    internal void Clear()
    {
        Array.Fill(_blocks, EmptyBlock);
        Array.Clear(_counts);
    }

    private void Grow(int blocks)
    {
        var old = _blocks.Length;
        var size = Math.Max(blocks, Math.Max(16, old * 2));
        Array.Resize(ref _counts, size);

        var grown = new Component?[size][];
        _blocks.CopyTo(grown, 0);
        Array.Fill(grown, EmptyBlock, old, size - old);
        Volatile.Write(ref _blocks, grown);
    }

    /// <summary>
    /// Every component in here is of the type the store was made for, so there is nothing to check in a release build.
    /// </summary>
    [MethodImpl(MethodImplOptions.AggressiveInlining)]
    private static T? As<T>(Component? comp) where T : IComponent?
    {
        DebugTools.Assert(comp is null or T);
        return Unsafe.As<Component?, T?>(ref comp);
    }
}
