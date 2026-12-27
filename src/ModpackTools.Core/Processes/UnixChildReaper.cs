using System.Diagnostics;
using System.Runtime.InteropServices;

namespace ModpackTools.Core.Processes;

internal static partial class UnixChildReaper
{
    private const int SetChildSubreaper = 36;
    private const int NoHang = 1;
    private const int Interrupted = 4;
    private const int ReapsPerPass = 32;
    private static readonly TimeSpan DrainBudget = TimeSpan.FromMilliseconds(40);
    private static readonly object Gate = new();
    private static readonly Dictionary<int, WindowsProcess> Workers = [];
    private static bool enabled;
    private static int pendingStarts;

    internal static bool TryEnable()
    {
        if (!OperatingSystem.IsLinux()) return false;
        lock (Gate)
        {
            if (!enabled) enabled = ProcessControl(SetChildSubreaper, 1, 0, 0, 0) == 0;
            return enabled;
        }
    }

    internal static int Start(WindowsProcess process)
    {
        lock (Gate) pendingStarts++;
        int pid = 0;
        try
        {
            if (process.Start()) pid = process.Id;
            return pid;
        }
        finally
        {
            lock (Gate)
            {
                if (enabled && pid > 0) Workers[pid] = process;
                pendingStarts--;
            }
        }
    }

    internal static void Unregister(WindowsProcess process, int pid)
    {
        lock (Gate)
        {
            if (Workers.TryGetValue(pid, out var current) && ReferenceEquals(current, process)) Workers.Remove(pid);
        }
    }

    internal static bool ReapAvailable(WindowsProcess process, int group)
    {
        lock (Gate)
        {
            if (!Workers.TryGetValue(group, out var current) || !ReferenceEquals(current, process)) return true;
            // A new helper must publish its PID before an older cleanup can reap
            // the same numeric group. OS startup never holds the registry lock.
            if (pendingStarts != 0) return false;
            for (int attempt = 0; attempt < ReapsPerPass; attempt++)
            {
                int reaped = WaitPid(-group, 0, NoHang);
                if (reaped > 0) continue;
                if (reaped == 0) return false;
                // ECHILD includes processes already reaped by the runtime. An
                // unavailable reap is best effort; the group check still runs.
                if (Marshal.GetLastPInvokeError() != Interrupted) return true;
            }
            return false;
        }
    }

    internal static async Task DrainAsync(WindowsProcess process, int group, CancellationToken cleanup)
    {
        long start = Stopwatch.GetTimestamp();
        while (!ReapAvailable(process, group))
        {
            if (cleanup.IsCancellationRequested || Stopwatch.GetElapsedTime(start) >= DrainBudget) return;
            await Task.Delay(TimeSpan.FromMilliseconds(2)).ConfigureAwait(false);
        }
    }

    [LibraryImport("libc", EntryPoint = "prctl", SetLastError = true)]
    private static partial int ProcessControl(int option, nuint value, nuint zero1, nuint zero2, nuint zero3);

    [LibraryImport("libc", EntryPoint = "waitpid", SetLastError = true)]
    private static partial int WaitPid(int pid, nint status, int flags);
}
