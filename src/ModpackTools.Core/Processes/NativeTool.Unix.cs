using System.ComponentModel;
using System.Text;
using System.Text.Json;

namespace ModpackTools.Core.Processes;

public static partial class NativeTool
{
    private static async Task<NativeToolResult> RunUnixAsync(WindowsProcess process, byte[] payload, string executable,
        string directory, NativeToolLimits limits, CancellationToken cancellation)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw Error("ProcessOwnershipFailed", "A native tool process group is unavailable on this operating system", executable);

        using var deadline = new CancellationTokenSource(limits.TimeoutMilliseconds);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(cancellation, deadline.Token);
        int pid = 0;
        int group = 0;
        Task<byte[]>? stderr = null;
        Task<int>? trailer = null;
        DomainException? failure = null;
        DomainException? drainFailure = null;
        NativeToolResult? result = null;

        try
        {
            try { pid = UnixChildReaper.Start(process); }
            catch (Win32Exception error) { throw Error("ProcessStartFailed", "Native helper could not start", process.StartInfo.FileName, error.Message); }
            if (pid == 0) throw Error("ProcessStartFailed", "Native helper did not start", process.StartInfo.FileName);

            var commands = process.StandardInput.BaseStream;
            var response = process.StandardOutput.BaseStream;
            stderr = CaptureErrorAsync(process.StandardError.BaseStream);
            await UnixToolHost.StartWorkerAsync(commands, response, stop.Token).WaitAsync(stop.Token).ConfigureAwait(false);
            group = pid;
            await UnixToolHost.WriteFrameAsync(commands, payload, stop.Token).WaitAsync(stop.Token).ConfigureAwait(false);
            int maximum = checked(limits.MaximumOutputBytes * 6 + 65536);
            var bytes = await UnixToolHost.ReadFrameAsync(response, maximum, stop.Token).WaitAsync(stop.Token).ConfigureAwait(false);
            trailer = response.ReadAsync(new byte[1]).AsTask();
            result = ReadResult(bytes);
            CheckResult(result, executable);
        }
        catch (OperationCanceledException)
        {
            failure = drainFailure ?? (cancellation.IsCancellationRequested
                ? new DomainException("Core.OperationCancelled", "Native tool execution was cancelled", "retry when ready", "OperationStopped", executable)
                : Error("ProcessTimeout", "Native tool deadline expired", executable, category: "OperationStopped"));
        }
        catch (DomainException error) { failure = error; }
        catch (EndOfStreamException error)
        { failure = Error("InvalidHelperResult", "Native helper exited before its private result was complete", process.StartInfo.FileName, error.Message); }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or JsonException)
        { failure = Error("ProcessIoFailed", "Native tool protocol IO failed", executable, error.Message); }
        finally
        {
            if (pid != 0)
            {
                using var cleanup = new CancellationTokenSource(limits.CleanupMilliseconds);
                if (trailer is null) stop.Cancel();
                try
                {
                    var graceMilliseconds = group == 0 ? 0 : Math.Min(50, limits.CleanupMilliseconds / 2);
                    var workerExit = StopUnixWorkerAsync(process, graceMilliseconds, cleanup.Token);
                    try { process.CloseInputLease(); }
                    finally { await workerExit.ConfigureAwait(false); }
                    if (group != 0)
                    {
                        _ = UnixChildReaper.ReapAvailable(process, group);
                        while (!UnixProcessGroup.IsQuiescent(group))
                        {
                            await Task.Delay(10, cleanup.Token).ConfigureAwait(false);
                            _ = UnixChildReaper.ReapAvailable(process, group);
                        }
                        await UnixChildReaper.DrainAsync(process, group, cleanup.Token).ConfigureAwait(false);
                    }
                }
                catch (Exception error) when (error is DomainException or OperationCanceledException or Win32Exception
                    or InvalidOperationException or IOException or UnauthorizedAccessException)
                {
                    var retained = Error("ProcessOwnershipUncertain", "Tool termination could not be confirmed; retain its stage", directory,
                        "Primary: " + (failure?.Message ?? "completed") + "; Cleanup: " + error.Message
                        + (error is DomainException { Details: { } details } ? " (" + details + ")" : ""), "OperationStopped");
                    retained.Data["ModpackTools.RetainStage"] = true;
                    failure = retained;
                }

                try
                {
                    if (trailer is not null && await trailer.WaitAsync(cleanup.Token).ConfigureAwait(false) != 0)
                        failure ??= Error("InvalidHelperResult", "Native helper produced trailing result bytes", process.StartInfo.FileName);
                    if (stderr is not null && await stderr.WaitAsync(cleanup.Token).ConfigureAwait(false) is { Length: > 0 } errors)
                        failure ??= Error("InvalidHelperResult", "Native helper failed outside its private result protocol", process.StartInfo.FileName,
                            Encoding.UTF8.GetString(errors));
                }
                catch (Exception error) when (error is DomainException or OperationCanceledException or IOException)
                {
                    failure ??= drainFailure ?? Error("ProcessIoFailed", "Native helper output could not be read", process.StartInfo.FileName, error.Message);
                }
                finally
                {
                    UnixChildReaper.Unregister(process, pid);
                    stop.Cancel();
                }
            }
        }

        if (failure is not null) throw failure;
        return result!;

        async Task<byte[]> CaptureErrorAsync(Stream stream)
        {
            try { return await ReadBoundedAsync(stream, 65536, CancellationToken.None).ConfigureAwait(false); }
            catch (Exception error) when (error is DomainException or IOException)
            {
                drainFailure = error as DomainException ?? Error("ProcessIoFailed", "Native helper output could not be read", process.StartInfo.FileName, error.Message);
                stop.Cancel();
                throw drainFailure;
            }
        }
    }

    private static async Task StopUnixWorkerAsync(WindowsProcess process, int graceMilliseconds, CancellationToken cleanup)
    {
        var exit = process.WaitForExitAsync();
        if (graceMilliseconds > 0 && !exit.IsCompleted)
            await Task.WhenAny(exit, Task.Delay(graceMilliseconds, cleanup)).ConfigureAwait(false);
        // A suspended worker cannot see lease EOF. Terminating it closes the
        // guard's lease so the guard can terminate the verified group.
        if (!exit.IsCompleted && !process.HasExited) process.Kill(entireProcessTree: false);
        await exit.WaitAsync(cleanup).ConfigureAwait(false);
    }
}
