using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ModpackTools.Core.Processes;

internal static partial class UnixProcessGroup
{
    private const int NoSuchProcess = 3;
    private const int KillSignal = 9;

    internal static int EnterSession()
    {
        int group = CreateSession();
        if (group <= 1 || group != Environment.ProcessId)
            throw Failure("Native tool could not establish a private process group");
        return group;
    }

    internal static bool IsGuardFor(int group) => group > 1 && group == GetParentProcess() && IsInSession(group);

    internal static void TerminateCurrent(int group)
    {
        // A live member signals its own group. The caller never signals a numeric
        // group ID that could have been recycled after the helper exited.
        if (!IsInSession(group)) throw new InvalidOperationException("Owned tool process group changed unexpectedly");
        if (Signal(0, KillSignal) != 0) throw Failure("Native tool process group could not be stopped");
    }

    internal static bool IsQuiescent(int group)
    {
        if (group <= 1) throw new ArgumentOutOfRangeException(nameof(group));
        if (IsMissing(group)) return true;
        if (!OperatingSystem.IsLinux()) return false;

        // A live kernel group followed by an empty proc scan is inconclusive.
        // Confirm only-dead membership twice, or confirm that the group is gone.
        var observed = ReadLinuxGroup(group);
        if (observed == LinuxGroupState.Active) return false;
        if (observed == LinuxGroupState.OnlyDead && ReadLinuxGroup(group) == LinuxGroupState.OnlyDead) return true;
        return IsMissing(group);
    }

    private static bool IsMissing(int group)
    {
        if (Signal(-group, 0) != 0)
        {
            if (Marshal.GetLastPInvokeError() == NoSuchProcess) return true;
            throw Failure("Native tool process group could not be checked");
        }

        return false;
    }

    private static LinuxGroupState ReadLinuxGroup(int group)
    {
        // Container init processes do not always reap orphans. A zombie can keep
        // a Linux group visible to kill(0) but cannot access the staging directory.
        bool seen = false;
        foreach (var directory in Directory.EnumerateDirectories("/proc"))
        {
            if (!int.TryParse(Path.GetFileName(directory), NumberStyles.None, CultureInfo.InvariantCulture, out _)) continue;
            string stat;
            try { stat = File.ReadAllText(Path.Combine(directory, "stat")); }
            catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { continue; }
            int commandEnd = stat.LastIndexOf(')');
            if (commandEnd < 0 || commandEnd + 2 >= stat.Length) throw new IOException("Invalid Linux process stat");
            var fields = stat[(commandEnd + 2)..].Split(' ', 4, StringSplitOptions.RemoveEmptyEntries);
            if (fields.Length != 4 || !int.TryParse(fields[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int processGroup))
                throw new IOException("Invalid Linux process group stat");
            if (processGroup != group) continue;
            seen = true;
            if (fields[0] is not ("Z" or "X" or "x")) return LinuxGroupState.Active;
        }
        return seen ? LinuxGroupState.OnlyDead : LinuxGroupState.Unobserved;
    }

    private enum LinuxGroupState { Unobserved, OnlyDead, Active }

    private static bool IsInSession(int group) => group > 1 && GetGroup() == group && GetSession(0) == group;

    private static DomainException Failure(string message) => new("Build.ProcessOwnershipFailed", message,
        "inspect the native tool host and retry", "ResourceUnavailable", details: new Win32Exception(Marshal.GetLastPInvokeError()).Message);

    [LibraryImport("libc", EntryPoint = "setsid", SetLastError = true)]
    private static partial int CreateSession();

    [LibraryImport("libc", EntryPoint = "getpgrp")]
    private static partial int GetGroup();

    [LibraryImport("libc", EntryPoint = "getsid")]
    private static partial int GetSession(int pid);

    [LibraryImport("libc", EntryPoint = "getppid")]
    private static partial int GetParentProcess();

    [LibraryImport("libc", EntryPoint = "kill", SetLastError = true)]
    private static partial int Signal(int pid, int signal);
}
