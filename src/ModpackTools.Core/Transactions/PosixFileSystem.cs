using System.ComponentModel;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace ModpackTools.Core.Transactions;

// Native flags and layouts below are for the two supported 64-bit Unix ABIs.
internal static partial class PosixFileSystem
{
    private const int Missing = 2;
    private const int Exists = 17;
    private const int NotDirectory = 20;
    private const int TypeMask = 0xf000;
    private const int DirectoryType = 0x4000;
    private const int RegularType = 0x8000;
    private const int LinkType = 0xa000;
    private const int PrivateDirectoryMode = 0x1c0; // 0700
    private static bool Darwin => OperatingSystem.IsMacOS();
    private static int DirectoryFlag => Darwin ? 0x100000 : 0x10000;
    private static int NoFollow => Darwin ? 0x100 : 0x20000;
    private static int NonBlocking => Darwin ? 0x4 : 0x800;
    private static int CloseOnExec => Darwin ? 0x1000000 : 0x80000;
    private static int AtNoFollow => Darwin ? 0x20 : 0x100;

    internal static string NormalizeSystemPath(string path)
    {
        var absolute = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        if (!Darwin) return absolute;

        // Darwin's standard temporary directories may use either spelling.
        // Resolve only the fixed OS aliases and verify the link's exact target.
        var separator = absolute.IndexOf('/', 1);
        var first = separator < 0 ? absolute : absolute[..separator];
        if (first is not ("/tmp" or "/var")) return absolute;

        var target = new DirectoryInfo(first).LinkTarget;
        var canonical = "/private" + first;
        return target == canonical || target == canonical[1..] ? "/private" + absolute : absolute;
    }

    internal static (SafeFileHandle Handle, ProjectPhysicalIdentity Identity) OpenIdentity(string path)
    {
        var absolute = NormalizeSystemPath(path);
        var directory = OpenDirectory(absolute);
        try
        {
            var status = StatusOf(directory, absolute);
            if (!Darwin)
                return (directory, new(absolute, status.FileIdentity));

            var resolved = RealPath(absolute, 0);
            if (resolved == 0)
                throw Failure(absolute, Marshal.GetLastPInvokeError());
            string canonical;
            try { canonical = Marshal.PtrToStringUTF8(resolved) ?? throw Failure(absolute, 22); }
            finally { Free(resolved); }
            using var current = OpenDirectory(canonical);
            if (!StatusOf(current, canonical).IsSameFile(status))
                throw WindowsProjectIdentity.Error("ConcurrentChange", "Directory identity changed during canonicalization", absolute);
            return (directory, new(Path.TrimEndingDirectorySeparator(canonical), status.FileIdentity));
        }
        catch { directory.Dispose(); throw; }
    }

    internal static void GuardPath(string path)
    {
        var absolute = NormalizeSystemPath(path);
        if (absolute == "/") return;
        try
        {
            using var parent = OpenParent(absolute);
            _ = ReadEntry(parent, Path.GetFileName(absolute), absolute);
        }
        catch (DirectoryNotFoundException)
        {
            // Callers also guard paths that they may create. Every existing
            // parent up to the first missing component was checked.
        }
    }

    internal static FileStream OpenRead(string path)
    {
        var absolute = NormalizeSystemPath(path);
        using var parent = OpenParent(absolute);
        return OpenRead(parent, Path.GetFileName(absolute), absolute);
    }

    internal static FileStream OpenRead(SafeFileHandle parent, string leaf, string path)
    {
        var before = ReadEntry(parent, leaf, path) ?? throw new FileNotFoundException("File not found.", path);
        if (!before.IsRegular) throw UnsupportedType(path);

        int descriptor = OpenAt(Descriptor(parent), leaf, NoFollow | NonBlocking | CloseOnExec, 0);
        if (descriptor < 0) throw Failure(path, Marshal.GetLastPInvokeError());
        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        try
        {
            var after = StatusOf(handle, path);
            if (!after.IsRegular || !before.IsSameFile(after))
                throw WindowsProjectIdentity.Error("ConcurrentChange", "File identity changed while it was opened", path);
            return new FileStream(handle, FileAccess.Read, 65536);
        }
        catch { handle.Dispose(); throw; }
    }

    internal static SafeFileHandle OpenParent(string absolute, bool create = false) =>
        OpenDirectory(Path.GetDirectoryName(absolute) ?? throw UnsupportedType(absolute), create);

    internal static SafeFileHandle OpenDirectory(string path, bool create = false)
    {
        var absolute = NormalizeSystemPath(path);
        int descriptor = OpenAt(Darwin ? -2 : -100, "/", DirectoryFlag | NoFollow | CloseOnExec, 0);
        if (descriptor < 0) throw Failure("/", Marshal.GetLastPInvokeError());

        var current = new SafeFileHandle(descriptor, ownsHandle: true);
        try
        {
            var traversed = "/";
            foreach (var component in absolute.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                traversed = Path.Combine(traversed, component);
                descriptor = OpenAt(Descriptor(current), component, DirectoryFlag | NoFollow | CloseOnExec, 0);
                if (descriptor < 0 && Marshal.GetLastPInvokeError() == Missing && create)
                {
                    if (MakeDirectoryAt(Descriptor(current), component, PrivateDirectoryMode) != 0
                        && Marshal.GetLastPInvokeError() != Exists)
                        throw Failure(traversed, Marshal.GetLastPInvokeError());
                    descriptor = OpenAt(Descriptor(current), component, DirectoryFlag | NoFollow | CloseOnExec, 0);
                }
                if (descriptor < 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    // No-follow directory opens use different errors for links
                    // across kernels. Inspect the entry for a precise diagnosis.
                    _ = ReadEntry(current, component, traversed);
                    if (error == NotDirectory) throw UnsupportedType(traversed);
                    throw Failure(traversed, error);
                }

                current.Dispose();
                current = new SafeFileHandle(descriptor, ownsHandle: true);
            }

            return current;
        }
        catch { current.Dispose(); throw; }
    }

    internal static bool TryCreateDirectory(string path)
    {
        var absolute = NormalizeSystemPath(path);
        if (absolute == "/") return false;
        using var parent = OpenParent(absolute);
        var name = Path.GetFileName(absolute);
        _ = ReadEntry(parent, name, absolute);
        return MakeDirectoryAt(Descriptor(parent), name, PrivateDirectoryMode) == 0;
    }

    internal static void AssertStreamBytes(SafeFileHandle file, long maximum, string path)
    {
        var status = StatusOf(file, path);
        if (!status.IsRegular && !status.IsDirectory) throw UnsupportedType(path);
        if (status.IsRegular && status.Size > maximum)
            throw new DomainException("Transaction.ResourceLimit", "File data exceeds the copy byte quota",
                "use an explicit bounded byte quota", "LimitsExceeded", path);
    }

    internal static EntryStatus StatusOf(SafeFileHandle handle, string path)
    {
        if (Darwin)
        {
            if (DarwinStat(Descriptor(handle), out var status) == 0)
                return new((uint)status.Device, status.Inode, status.Mode, status.Size);
        }
        else if (LinuxStat(Descriptor(handle), out var status) == 0)
            return new(status.Device, status.Inode, status.Mode, status.Size);

        throw Failure(path, Marshal.GetLastPInvokeError());
    }

    internal static EntryStatus? ReadEntry(SafeFileHandle parent, string leaf, string path)
    {
        EntryStatus status;
        int result;
        if (Darwin)
        {
            result = DarwinStatAt(Descriptor(parent), leaf, out var value, AtNoFollow);
            status = new((uint)value.Device, value.Inode, value.Mode, value.Size);
        }
        else
        {
            result = LinuxStatAt(Descriptor(parent), leaf, out var value, AtNoFollow);
            status = new(value.Device, value.Inode, value.Mode, value.Size);
        }
        if (result != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == Missing) return null;
            throw Failure(path, error);
        }
        if ((status.Mode & TypeMask) == LinkType)
            throw WindowsProjectIdentity.Error("LinkedPath", "Transaction paths must not traverse symbolic links", path);
        if (!status.IsRegular && !status.IsDirectory) throw UnsupportedType(path);
        return status;
    }

    internal readonly record struct EntryStatus(ulong Device, ulong Inode, uint Mode, long Size)
    {
        internal bool IsDirectory => (Mode & TypeMask) == DirectoryType;
        internal bool IsRegular => (Mode & TypeMask) == RegularType;
        internal bool IsSameFile(EntryStatus other) => Device == other.Device && Inode == other.Inode;
        // The journal format uses 48 hex digits. Namespace these identities
        // without changing Windows identities or the journal schema.
        internal string FileIdentity => $"{(Darwin ? 2 : 1):x16}{Device:x16}{Inode:x16}";
    }

    private static int Descriptor(SafeFileHandle handle) => handle.DangerousGetHandle().ToInt32();
    private static DomainException UnsupportedType(string path) =>
        WindowsProjectIdentity.Error("UnsupportedTopology", "Transaction paths require regular files or directories", path);
    private static Exception Failure(string path, int error) => error switch
    {
        Missing => new DirectoryNotFoundException("Directory does not exist: " + path),
        13 or 1 => new UnauthorizedAccessException("Cannot access path: " + path),
        _ => new IOException($"Could not access '{path}': {new Win32Exception(error).Message}")
    };

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct LinuxStatus
    {
        [FieldOffset(0)] public ulong Device;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(24)] public uint Mode;
        [FieldOffset(48)] public long Size;
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinStatus
    {
        [FieldOffset(0)] public int Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(96)] public long Size;
    }

    [LibraryImport("libc", EntryPoint = "openat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenAt(int directory, string path, int flags, uint mode);
    [LibraryImport("libc", EntryPoint = "mkdirat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MakeDirectoryAt(int directory, string path, uint mode);
    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int LinuxStat(int descriptor, out LinuxStatus status);
    [LibraryImport("libc", EntryPoint = "fstatat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LinuxStatAt(int directory, string path, out LinuxStatus status, int flags);
    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int DarwinStat(int descriptor, out DarwinStatus status);
    [LibraryImport("libc", EntryPoint = "fstatat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int DarwinStatAt(int directory, string path, out DarwinStatus status, int flags);
    [LibraryImport("libc", EntryPoint = "realpath$DARWIN_EXTSN", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint RealPath(string path, nint result);
    [LibraryImport("libc", EntryPoint = "free")]
    private static partial void Free(nint pointer);
}
