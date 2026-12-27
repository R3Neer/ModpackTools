using ModpackTools.Core;

namespace ModpackTools.Cli;

internal sealed class NativeOutputBuffer(string operation, string hint) : MemoryStream
{
    internal const int MaximumBytes = 64 * 1024 * 1024;

    // A MemoryStream owns a non-pooled array. The bounded slice stays valid after disposal.
    internal CommandResult Finish(ResultView? view) => new(GetBuffer().AsMemory(0, checked((int)Length)), view);

    private void Guard(int count)
    {
        if (count > MaximumBytes - Length)
            throw new DomainException("Core.OutputLimit", operation + " output exceeds64MiB", hint, "LimitsExceeded");
    }
    public override void Write(byte[] buffer, int offset, int count) { Guard(count); base.Write(buffer, offset, count); }
    public override void Write(ReadOnlySpan<byte> buffer) { Guard(buffer.Length); base.Write(buffer); }
}
