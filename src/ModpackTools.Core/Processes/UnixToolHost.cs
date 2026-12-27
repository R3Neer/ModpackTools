using System.Buffers.Binary;
using System.Diagnostics;

namespace ModpackTools.Core.Processes;

internal static class UnixToolHost
{
    internal const int MaximumRequest = 1024 * 1024;
    private const byte Worker = 1;
    private const byte Guard = 2;
    private const byte Ready = 3;
    private static ReadOnlySpan<byte> Magic => "ModpackTools owned process/1\n"u8;

    internal static async Task StartWorkerAsync(Stream commands, Stream response, CancellationToken cancellation)
    {
        await SendRoleAsync(commands, Worker, cancellation).ConfigureAwait(false);
        await ReadReadyAsync(response, cancellation).ConfigureAwait(false);
    }

    internal static async Task<byte[]> ReadFrameAsync(Stream source, int maximum, CancellationToken cancellation = default)
    {
        var header = new byte[sizeof(int)];
        await source.ReadExactlyAsync(header, cancellation).ConfigureAwait(false);
        int size = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (size <= 0) throw new IOException("Invalid native tool host frame length");
        if (size > maximum) throw new DomainException("Build.ProcessOutputLimit", "Native tool host frame exceeds its byte quota",
            "check the executable and its output", "LimitsExceeded");
        var payload = new byte[size];
        await source.ReadExactlyAsync(payload, cancellation).ConfigureAwait(false);
        return payload;
    }

    internal static async Task WriteFrameAsync(Stream destination, ReadOnlyMemory<byte> payload, CancellationToken cancellation = default)
    {
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, payload.Length);
        await destination.WriteAsync(header, cancellation).ConfigureAwait(false);
        await destination.WriteAsync(payload, cancellation).ConfigureAwait(false);
        await destination.FlushAsync(cancellation).ConfigureAwait(false);
    }

    internal static async Task<int> RunAsync(Func<byte[], Task<ReadOnlyMemory<byte>>> execute)
    {
        using var commands = Console.OpenStandardInput();
        using var response = Console.OpenStandardOutput();
        var start = new byte[Magic.Length + 1];
        try { await commands.ReadExactlyAsync(start).ConfigureAwait(false); }
        catch (EndOfStreamException) { return 1; }
        if (!start.AsSpan(0, Magic.Length).SequenceEqual(Magic)) return 1;
        return start[^1] switch
        {
            Worker => await RunWorkerAsync(commands, response, execute).ConfigureAwait(false),
            Guard => await RunGuardAsync(commands, response).ConfigureAwait(false),
            _ => 1
        };
    }

    private static async Task<int> RunWorkerAsync(Stream commands, Stream response, Func<byte[], Task<ReadOnlyMemory<byte>>> execute)
    {
        int group = UnixProcessGroup.EnterSession();
        try
        {
            SendReady(response);
            var request = await ReadFrameAsync(commands, MaximumRequest).ConfigureAwait(false);
            var callerGone = WatchLeaseAsync(commands, group);
            using var guard = StartGuard();
            var guardReady = ArmGuardAsync(guard, group);
            if (await Task.WhenAny(guardReady, callerGone).ConfigureAwait(false) != guardReady || callerGone.IsCompleted) return 1;
            await guardReady.ConfigureAwait(false);

            // The guard must be armed before a tool or any descendants can start.
            var guardGone = WatchGuardAsync(guard, group);
            if (guardGone.IsCompleted || callerGone.IsCompleted) return 1;
            var result = execute(request);
            if (await Task.WhenAny(result, callerGone, guardGone).ConfigureAwait(false) != result) return 1;

            var write = WriteFrameAsync(response, await result.ConfigureAwait(false));
            if (await Task.WhenAny(write, callerGone, guardGone).ConfigureAwait(false) != write) return 1;
            await write.ConfigureAwait(false);
            await Task.WhenAny(callerGone, guardGone).ConfigureAwait(false);
            return 0;
        }
        finally { UnixProcessGroup.TerminateCurrent(group); }
    }

    private static async Task<int> RunGuardAsync(Stream commands, Stream response)
    {
        var header = new byte[sizeof(int)];
        await commands.ReadExactlyAsync(header).ConfigureAwait(false);
        int group = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (!UnixProcessGroup.IsGuardFor(group)) return 1;
        try
        {
            SendReady(response);
            await WatchLeaseAsync(commands, group).ConfigureAwait(false);
            return 0;
        }
        finally { UnixProcessGroup.TerminateCurrent(group); }
    }

    private static WindowsProcess StartGuard()
    {
        var host = Environment.ProcessPath ?? throw new InvalidOperationException("Native guard executable is unavailable");
        return WindowsProcess.StartNew(new ProcessStartInfo(host)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "--tool-child" }
        });
    }

    private static async Task ArmGuardAsync(WindowsProcess guard, int group)
    {
        var commands = guard.StandardInput.BaseStream;
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, group);
        await SendRoleAsync(commands, Guard, CancellationToken.None).ConfigureAwait(false);
        await commands.WriteAsync(header).ConfigureAwait(false);
        await commands.FlushAsync().ConfigureAwait(false);
        await ReadReadyAsync(guard.StandardOutput.BaseStream, CancellationToken.None).ConfigureAwait(false);
    }

    private static async Task SendRoleAsync(Stream destination, byte role, CancellationToken cancellation)
    {
        var header = new byte[Magic.Length + 1];
        Magic.CopyTo(header);
        header[^1] = role;
        await destination.WriteAsync(header, cancellation).ConfigureAwait(false);
        await destination.FlushAsync(cancellation).ConfigureAwait(false);
    }

    private static void SendReady(Stream response)
    {
        response.WriteByte(Ready);
        response.Flush();
    }

    private static async Task ReadReadyAsync(Stream response, CancellationToken cancellation)
    {
        var ready = new byte[1];
        await response.ReadExactlyAsync(ready, cancellation).ConfigureAwait(false);
        if (ready[0] != Ready) throw new IOException("Native tool host gave an invalid ownership acknowledgement");
    }

    private static async Task WatchLeaseAsync(Stream lease, int group)
    {
        // After the request, EOF or any extra command ends the lease.
        try { _ = await lease.ReadAsync(new byte[1]).ConfigureAwait(false); }
        catch (IOException) { }
        UnixProcessGroup.TerminateCurrent(group);
    }

    private static async Task WatchGuardAsync(WindowsProcess guard, int group)
    {
        try { await guard.WaitForExitAsync().ConfigureAwait(false); }
        finally { UnixProcessGroup.TerminateCurrent(group); }
    }
}
