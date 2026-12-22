using Robust.Shared.Timing;

namespace Robust.Shared.Network;

/// <summary>
/// Lupine: how far ahead of the server a client may date a message. The server holds such a message until its tick, so
/// without a limit one that never comes keeps it for good.
/// </summary>
internal static class NetTickLimit
{
    /// <summary>
    /// Seconds a client's message may wait. A stock client runs ahead by its ping and a few ticks of buffer, and one
    /// further ahead than this only has its message handled earlier, never dropped.
    /// </summary>
    public const int MaxSecondsAhead = 5;

    /// <summary>The message's own tick, or the furthest one allowed.</summary>
    public static GameTick Clamp(GameTick tick, IGameTiming timing)
    {
        // As ulong: near the end of the range the sum would wrap to a tick long past.
        var limit = timing.CurTick.Value + (ulong) timing.TickRate * MaxSecondsAhead;
        return tick.Value > limit ? new GameTick((uint) limit) : tick;
    }
}
