using System;
using System.Diagnostics;

namespace Robust.Shared.Network;

/// <summary>
/// Lupine: what one client has used lately of the game thread's time and of the server's input. Each figure drains at
/// its limit per second and may stand as high as <see cref="ClientBudgetLimits.BurstSeconds"/> seconds of it, so a
/// line that hangs and then delivers everything at once, or a server that did, stays within it.
/// </summary>
internal struct ClientBudget
{
    /// <summary>
    /// The most one message counts for, in seconds. An admin command that loads a map takes as long as it takes; a
    /// flood is made of many messages.
    /// </summary>
    public const double MaxSecondsPerMessage = 0.5;

    public double Messages;
    public double Bytes;
    public double TransferBytes;
    public double Seconds;

    private long _drained;

    /// <summary>Counts a message before it is handled.</summary>
    /// <param name="now">A <see cref="Stopwatch"/> timestamp.</param>
    /// <returns>The limit this puts the client over, if any.</returns>
    public ClientLimit AddMessage(long now, int bytes, bool transfer, ClientBudgetLimits limits)
    {
        Drain(now, limits);

        // Staff upload files through transfers, thousands of messages of 16 kB, so those only have a limit on bytes.
        if (transfer)
        {
            TransferBytes += bytes;
            return limits.Over(TransferBytes, limits.TransferBytes) ? ClientLimit.Transfer : ClientLimit.None;
        }

        Messages++;
        Bytes += bytes;

        if (limits.MessageBytes > 0 && bytes > limits.MessageBytes)
            return ClientLimit.Size;

        if (limits.Over(Messages, limits.Messages))
            return ClientLimit.Messages;

        return limits.Over(Bytes, limits.Bytes) ? ClientLimit.Bytes : ClientLimit.None;
    }

    /// <summary>Counts the time a message took to read or handle.</summary>
    /// <returns>The limit this puts the client over, if any.</returns>
    public ClientLimit AddTime(long now, long elapsed, ClientBudgetLimits limits)
    {
        Drain(now, limits);
        Seconds += Math.Min((double) elapsed / Stopwatch.Frequency, MaxSecondsPerMessage);
        return limits.Over(Seconds, limits.Seconds) ? ClientLimit.Time : ClientLimit.None;
    }

    private void Drain(long now, ClientBudgetLimits limits)
    {
        var elapsed = (double) (now - _drained) / Stopwatch.Frequency;
        if (elapsed <= 0)
            return;

        _drained = now;
        Messages = Drained(Messages, elapsed, limits.Messages);
        Bytes = Drained(Bytes, elapsed, limits.Bytes);
        TransferBytes = Drained(TransferBytes, elapsed, limits.TransferBytes);
        Seconds = Drained(Seconds, elapsed, limits.Seconds);
    }

    /// <summary>One that is off starts from nothing when it is turned on, not from all that came in meanwhile.</summary>
    private static double Drained(double used, double elapsed, double perSecond)
    {
        return perSecond > 0 ? Math.Max(0, used - elapsed * perSecond) : 0;
    }
}

/// <summary>Lupine: the limits of <see cref="ClientBudget"/>, per second. 0 turns one off.</summary>
internal sealed class ClientBudgetLimits
{
    public double Messages;
    public double Bytes;
    public double TransferBytes;
    public double Seconds;
    public double BurstSeconds;

    /// <summary>The most bytes one message may have.</summary>
    public int MessageBytes;

    public bool Over(double used, double perSecond)
    {
        return perSecond > 0 && used > perSecond * BurstSeconds;
    }
}

/// <summary>Lupine: which limit a client went over.</summary>
internal enum ClientLimit : byte
{
    None,
    Messages,
    Bytes,
    Transfer,
    Time,
    Size,
}

/// <summary>Lupine: a server's channel to a client, for code that handles its messages outside the net manager.</summary>
internal interface IClientBudgetChannel
{
    /// <summary>The client went over a limit and is being disconnected; nothing more from it is handled.</summary>
    bool Refused { get; }

    /// <summary>Counts time spent on a message of this client. Game thread only.</summary>
    /// <param name="elapsed">In <see cref="Stopwatch"/> ticks.</param>
    void AddHandlerTime(long elapsed);

    /// <summary>
    /// Counts an exception that handling a message of this client threw. Game thread only.
    /// </summary>
    /// <returns>False if the client has caused so many that this one shouldn't be logged.</returns>
    bool AddHandlerError();
}
