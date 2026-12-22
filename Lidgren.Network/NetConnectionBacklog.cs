using System;
using System.Runtime.CompilerServices;

namespace Lidgren.Network;

/// <summary>
/// Lupine: tells the engine whether a connection takes the reliable messages that wait for it. Compiled into Lidgren from
/// here, since what it reads is internal, so Lidgren's own repository stays as it is.
/// </summary>
public static class NetConnectionBacklog
{
    /// <summary>How many channels <see cref="Read"/> looks at.</summary>
    public const int Channels = NetConstants.NumTotalChannels;

    /// <summary>What <see cref="Read"/> gives for a channel with room to send, or one that isn't used.</summary>
    public const int HasRoom = -1;

    /// <summary>
    /// For each reliable channel with more to send than its window has room for, the sequence number it waits to have
    /// acknowledged. While that changes, the other side is taking messages, however many still wait.
    /// </summary>
    /// <remarks>
    /// The network thread may change these meanwhile. Each is one number that is only compared with the next reading, so
    /// a stale one does no harm.
    /// </remarks>
    /// <param name="connection">The connection to look at.</param>
    /// <param name="waitingFor">Filled in; needs a place for each of <see cref="Channels"/>.</param>
    public static void Read(NetConnection connection, Span<int> waitingFor)
    {
        for (var i = 0; i < Channels; i++)
        {
            waitingFor[i] = connection.m_sendChannels[i] is NetReliableSenderChannel channel
                            && channel.QueuedSendsCount > 0
                            && channel.GetFreeWindowSlots() <= 0
                ? WindowStart(channel)
                : HasRoom;
        }
    }

    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = "m_windowStart")]
    private static extern ref int WindowStart(NetReliableSenderChannel channel);
}
