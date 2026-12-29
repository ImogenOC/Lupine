using System;
using System.IO;

namespace Robust.Shared.Serialization;

/// <summary>
/// Lupine: collects what NetSerializer writes and hands it on in blocks. NetSerializer writes most values one byte at a
/// time, and on the pooled memory streams each of those calls divides the position by the block size to find its block.
/// The bytes, and their order, are the same.
/// </summary>
/// <remarks>
/// Each thread keeps one buffer. While that is in use, a nested call gets one of its own.
/// </remarks>
internal sealed class NetWriteBuffer : Stream
{
    internal const int Size = 16 * 1024;

    [ThreadStatic] private static NetWriteBuffer? _cached;

    private readonly byte[] _buffer = new byte[Size];
    private Stream? _target;
    private int _used;

    /// <summary>
    /// A buffer that writes to <paramref name="target"/>. Nothing has to reach it before <see cref="Flush"/>, and
    /// <see cref="Release"/> drops what is left.
    /// </summary>
    public static NetWriteBuffer Rent(Stream target)
    {
        var buffer = _cached ?? new NetWriteBuffer();
        _cached = null;
        buffer._target = target;
        buffer._used = 0;
        return buffer;
    }

    /// <summary>Gives the buffer back to this thread.</summary>
    public void Release()
    {
        _target = null;
        _used = 0;
        _cached = this;
    }

    public override bool CanRead => false;
    public override bool CanSeek => false;
    public override bool CanWrite => true;
    public override long Length => throw new NotSupportedException();

    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override void WriteByte(byte value)
    {
        var buffer = _buffer;
        var used = _used;
        if ((uint) used >= (uint) buffer.Length)
        {
            Flush();
            used = 0;
        }

        buffer[used] = value;
        _used = used + 1;
    }

    public override void Write(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length > _buffer.Length - _used)
        {
            Flush();
            if (bytes.Length >= _buffer.Length)
            {
                _target!.Write(bytes);
                return;
            }
        }

        bytes.CopyTo(_buffer.AsSpan(_used));
        _used += bytes.Length;
    }

    public override void Write(byte[] buffer, int offset, int count)
    {
        Write(buffer.AsSpan(offset, count));
    }

    /// <summary>Hands what was written so far to the target. The target itself isn't flushed.</summary>
    public override void Flush()
    {
        var used = _used;
        if (used == 0)
            return;

        _used = 0;
        _target!.Write(_buffer, 0, used);
    }

    public override int Read(byte[] buffer, int offset, int count) => throw new NotSupportedException();
    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();
    public override void SetLength(long value) => throw new NotSupportedException();
}
