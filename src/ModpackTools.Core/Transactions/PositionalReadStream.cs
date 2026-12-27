using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ModpackTools.Core.Transactions;

// FileStream over an externally opened Unix descriptor may read using the OS
// offset while tracking Seek only in its managed position. Use positional
// reads for archive readers and retain the original checked descriptor.
internal sealed partial class PositionalReadStream(FileStream file) : Stream
{
    private readonly SafeFileHandle handle = file.SafeFileHandle;
    private readonly long length = file.Length;
    private long position;

    public override bool CanRead => !handle.IsClosed;
    public override bool CanSeek => !handle.IsClosed;
    public override bool CanWrite => false;
    public override long Length => length;

    public override long Position
    {
        get => position;
        set
        {
            ArgumentOutOfRangeException.ThrowIfNegative(value);
            position = value;
        }
    }

    public override int Read(byte[] buffer, int offset, int count)
    {
        ValidateBufferArguments(buffer, offset, count);
        return Read(buffer.AsSpan(offset, count));
    }

    public override unsafe int Read(Span<byte> buffer)
    {
        ObjectDisposedException.ThrowIf(handle.IsClosed, this);
        if (position >= length || buffer.IsEmpty)
            return 0;

        int requested = (int)Math.Min(buffer.Length, length - position);
        fixed (byte* address = buffer)
        {
            while (true)
            {
                nint result = ReadAt(handle, address, (nuint)requested, position);
                if (result >= 0)
                {
                    int read = checked((int)result);
                    position += read;
                    return read;
                }

                int error = Marshal.GetLastPInvokeError();
                if (error != 4) // EINTR
                    throw new IOException("Unable to read from the verified file at its requested offset.", new Win32Exception(error));
            }
        }
    }

    [LibraryImport("libc", EntryPoint = "pread", SetLastError = true)]
    private static unsafe partial nint ReadAt(SafeFileHandle file, byte* address, nuint count, long offset);

    public override long Seek(long offset, SeekOrigin origin)
    {
        ObjectDisposedException.ThrowIf(handle.IsClosed, this);
        long target = origin switch
        {
            SeekOrigin.Begin => offset,
            SeekOrigin.Current => checked(position + offset),
            SeekOrigin.End => checked(length + offset),
            _ => throw new ArgumentOutOfRangeException(nameof(origin))
        };
        if (target < 0)
            throw new IOException("Cannot seek before the beginning of the file.");
        return position = target;
    }

    public override void Flush() { }

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();

    protected override void Dispose(bool disposing)
    {
        if (disposing)
            file.Dispose();
        base.Dispose(disposing);
    }
}
