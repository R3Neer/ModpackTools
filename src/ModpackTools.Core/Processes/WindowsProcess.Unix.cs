using System.ComponentModel;
using System.Runtime.InteropServices;

namespace ModpackTools.Core.Processes;

public sealed partial class WindowsProcess
{
    private static void StartDetachedUnix(string executable, string[] arguments)
    {
        if (!OperatingSystem.IsLinux() && !OperatingSystem.IsMacOS())
            throw new PlatformNotSupportedException("Detached startup is unavailable on this operating system");

        string?[] command = [executable, .. arguments, null];
        int error = SpawnDetached(executable, command, out var pid);
        if (error != 0) throw new Win32Exception(error);
        // A GUI may keep the opener alive after the command returns.
        // Reap only this child if the host is still around when it exits.
        _ = ReapDetachedChildAsync(pid);
    }

    private static async Task ReapDetachedChildAsync(int pid)
    {
        const int noHang = 1;
        const int interrupted = 4;
        while (true)
        {
            int result = WaitForDetachedChild(pid, 0, noHang);
            if (result > 0) return;
            if (result < 0)
            {
                if (Marshal.GetLastPInvokeError() == interrupted) continue;
                return;
            }
            await Task.Delay(TimeSpan.FromSeconds(1)).ConfigureAwait(false);
        }
    }

    [LibraryImport("ModpackTools.Posix", EntryPoint = "ModpackTools_SpawnDetached", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SpawnDetached(string executable, string?[] arguments, out int pid);

    [LibraryImport("libc", EntryPoint = "waitpid", SetLastError = true)]
    private static partial int WaitForDetachedChild(int pid, nint status, int flags);
}
