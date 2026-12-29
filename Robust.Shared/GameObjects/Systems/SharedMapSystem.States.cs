using System.Collections.Generic;
using System.Threading;
using Robust.Shared.Map;
using Robust.Shared.Map.Components;
using Robust.Shared.Maths;
using Robust.Shared.Timing;

namespace Robust.Shared.GameObjects;

// Lupine: a change to one tile of a map goes to every player, and each of them had every chunk of that map looked at and
// the changed ones copied. While the server builds states nothing changes the grids, so the first player to need a
// grid's recent chunks lists them for the others. The copies are kept on the chunks; see MapChunk.GetTileSnapshot.
public abstract partial class SharedMapSystem
{
    /// <summary>
    /// How many ticks before the first player's own the list starts, so that most others can use it as well.
    /// </summary>
    private const uint RecentChunkTicks = 10;

    private bool _buildingStates;
    private uint _stateBuild;

    /// <summary>
    /// Called on the main thread before states are built, possibly by several threads. No grid may change until
    /// <see cref="EndStates"/>.
    /// </summary>
    internal void BeginStates()
    {
        _stateBuild++;
        _buildingStates = true;
    }

    /// <summary>Called on the main thread once every state is built.</summary>
    internal void EndStates()
    {
        _buildingStates = false;
    }

    /// <summary>
    /// At least the chunks that changed since a tick, in the grid's order. The caller still has to check each of them.
    /// </summary>
    private IEnumerable<KeyValuePair<Vector2i, MapChunk>> GetRecentChunks(MapGridComponent grid, GameTick fromTick)
    {
        if (!_buildingStates)
            return grid.Chunks;

        // Two threads may both make one, and either will do.
        var recent = Volatile.Read(ref grid.RecentChunks);
        if (recent == null || recent.Build != _stateBuild || recent.From > fromTick)
        {
            recent = new RecentGridChunks(_stateBuild, new GameTick(fromTick.Value - System.Math.Min(fromTick.Value, RecentChunkTicks)));
            foreach (var (index, chunk) in grid.Chunks)
            {
                if (chunk.LastTileModifiedTick >= recent.From)
                    recent.Chunks.Add(new KeyValuePair<Vector2i, MapChunk>(index, chunk));
            }

            Volatile.Write(ref grid.RecentChunks, recent);
        }

        return recent.Chunks;
    }
}

/// <summary>
/// Lupine: the chunks of a grid that changed on <paramref name="from"/> or later, for one round of building states.
/// Never changed once another thread can see it.
/// </summary>
internal sealed class RecentGridChunks(uint build, GameTick from)
{
    public readonly uint Build = build;
    public readonly GameTick From = from;
    public readonly List<KeyValuePair<Vector2i, MapChunk>> Chunks = new();
}
