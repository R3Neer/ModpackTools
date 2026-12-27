using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;

namespace ModpackTools.Core.Processes;

internal static partial class UnixProcessGroup
{
    private const int NoSuchProcess = 3;
    private const int PermissionDenied = 1;
    private const int KillSignal = 9;
    private const uint MacListProcessGroup = 2;
    private const int MacShortProcessInfo = 13;
    private const uint MacZombie = 5;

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

        // A live kernel group followed by an empty membership scan is inconclusive.
        // Confirm only-dead membership twice, or confirm that the group is gone.
        var observed = ReadGroup(group);
        if (observed == GroupState.Active) return false;
        if (observed == GroupState.OnlyDead && ReadGroup(group) == GroupState.OnlyDead) return true;
        return IsMissing(group);
    }

    private static bool IsMissing(int group)
    {
        if (Signal(-group, 0) == 0) return false;
        int error = Marshal.GetLastPInvokeError();
        if (error == NoSuchProcess) return true;
        // Darwin can return EPERM for a group containing only zombies.
        // Its membership still needs to be examined.
        if (OperatingSystem.IsMacOS() && error == PermissionDenied) return false;
        throw Failure("Native tool process group could not be checked", error);
    }

    private static GroupState ReadGroup(int group) => OperatingSystem.IsMacOS() ? ReadMacGroup(group) : ReadLinuxGroup(group);

    private static GroupState ReadLinuxGroup(int group)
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
            if (fields[0] is not ("Z" or "X" or "x")) return GroupState.Active;
        }
        return seen ? GroupState.OnlyDead : GroupState.Unobserved;
    }

    private static unsafe GroupState ReadMacGroup(int group)
    {
        Span<int> members = stackalloc int[128];
        int capacity = members.Length * sizeof(int);
        int bytes;
        fixed (int* buffer = members)
            bytes = MacListProcesses(MacListProcessGroup, (uint)group, buffer, capacity);
        int error = Marshal.GetLastPInvokeError();
        if (bytes < 0 || bytes % sizeof(int) != 0 || (bytes == 0 && error != 0))
            throw Failure("Native tool process group membership could not be read", error);
        if (bytes == 0 || bytes >= capacity) return GroupState.Unobserved;

        bool seen = false;
        foreach (int pid in members[..(bytes / sizeof(int))])
        {
            int read = MacProcessInfo(pid, MacShortProcessInfo, includeZombie: 1, out var process, sizeof(MacShortInfo));
            if (read != sizeof(MacShortInfo))
            {
                error = Marshal.GetLastPInvokeError();
                if (read == 0 && error == NoSuchProcess) continue;
                throw Failure("Native tool process group member could not be read", error);
            }
            if (process.Id != (uint)pid || process.Group != (uint)group) continue;
            seen = true;
            if (process.Status != MacZombie) return GroupState.Active;
        }
        return seen ? GroupState.OnlyDead : GroupState.Unobserved;
    }

    // Darwin's proc_bsdshortinfo contains sixteen 32-bit words. The first
    // four are PID, parent PID, process group and process state.
    [StructLayout(LayoutKind.Explicit, Size = 64)]
    private struct MacShortInfo
    {
        [FieldOffset(0)] internal uint Id;
        [FieldOffset(8)] internal uint Group;
        [FieldOffset(12)] internal uint Status;
    }

    private enum GroupState { Unobserved, OnlyDead, Active }

    private static bool IsInSession(int group) => group > 1 && GetGroup() == group && GetSession(0) == group;

    private static DomainException Failure(string message) => Failure(message, Marshal.GetLastPInvokeError());

    private static DomainException Failure(string message, int error) => new("Build.ProcessOwnershipFailed", message,
        "inspect the native tool host and retry", "ResourceUnavailable", details: $"errno {error}: {new Win32Exception(error).Message}");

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

    [LibraryImport("/usr/lib/libproc.dylib", EntryPoint = "proc_listpids", SetLastError = true)]
    private static unsafe partial int MacListProcesses(uint type, uint group, int* buffer, int bytes);

    [LibraryImport("/usr/lib/libproc.dylib", EntryPoint = "proc_pidinfo", SetLastError = true)]
    private static partial int MacProcessInfo(int pid, int flavor, ulong includeZombie, out MacShortInfo process, int bytes);
}
