using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using Robust.Shared.Utility;

namespace Robust.Server.Network.Transfer;

#pragma warning disable RA0004 // Task.Result, only read once the task is done.

/// <summary>
/// Lupine: a transfer started while its player is moved to the game connection. An asynchronous write waits for the move
/// and fails if the player leaves instead. A synchronous one could be holding up the thread that finishes the move, so it
/// drops the whole transfer. Nothing is copied or kept here.
/// </summary>
/// <param name="moved">Done when the move is over, with whether it worked.</param>
/// <param name="start">Starts the transfer on the new connection.</param>
internal sealed class HeldTransferStream(Task<bool> moved, Func<Stream> start) : SaneStream
{
    private Stream? _inner;
    private bool _dropped;

    public override bool CanWrite => true;

    public override void Write(ReadOnlySpan<byte> buffer)
    {
        OpenNow()?.Write(buffer);
    }

    public override void Flush()
    {
        OpenNow()?.Flush();
    }

    public override Task WriteAsync(byte[] buffer, int offset, int count, CancellationToken cancel)
    {
        return WriteAsync(buffer.AsMemory(offset, count), cancel).AsTask();
    }

    public override async ValueTask WriteAsync(ReadOnlyMemory<byte> buffer, CancellationToken cancel = default)
    {
        if (await OpenAsync(cancel).ConfigureAwait(false) is { } inner)
            await inner.WriteAsync(buffer, cancel).ConfigureAwait(false);
    }

    public override async Task FlushAsync(CancellationToken cancel)
    {
        if (await OpenAsync(cancel).ConfigureAwait(false) is { } inner)
            await inner.FlushAsync(cancel).ConfigureAwait(false);
    }

    protected override void Dispose(bool disposing)
    {
        if (!disposing || _dropped)
            return;

        var inner = Failed ? null : OpenNow();
        _dropped = true;
        inner?.Dispose();
    }

    public override async ValueTask DisposeAsync()
    {
        if (_dropped)
            return;

        var worked = await moved.ConfigureAwait(false);
        var inner = worked ? OpenNow() : null;
        _dropped = true;
        if (inner != null)
            await inner.DisposeAsync().ConfigureAwait(false);
    }

    private bool Failed => moved.IsCompleted && !moved.Result;

    /// <summary>The transfer itself, or null if this one is dropped.</summary>
    private Stream? OpenNow()
    {
        if (_dropped)
            return null;

        if (!moved.IsCompleted)
        {
            _dropped = true;
            return null;
        }

        if (Failed)
            throw new IOException("The player left while being moved to the game connection");

        return _inner ??= start();
    }

    private async Task<Stream?> OpenAsync(CancellationToken cancel)
    {
        if (!_dropped)
            await moved.WaitAsync(cancel).ConfigureAwait(false);

        return OpenNow();
    }
}
