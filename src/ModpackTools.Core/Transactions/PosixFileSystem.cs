using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text;
using Microsoft.Win32.SafeHandles;

namespace ModpackTools.Core.Transactions;

// Native flags and layouts below are for the two supported 64-bit Unix ABIs.
internal static partial class PosixFileSystem
{
    private const int Missing = 2;
    private const int Exists = 17;
    private const int NotDirectory = 20;
    private const int OrdinaryPermissions = 0x1ff; // 0777
    private const int TypeMask = 0xf000;
    private const int DirectoryType = 0x4000;
    private const int RegularType = 0x8000;
    private const int LinkType = 0xa000;
    private const int PrivateDirectoryMode = 0x1c0; // 0700
    private static readonly UTF8Encoding StrictUtf8 = new(false, true);
    private static bool Darwin => OperatingSystem.IsMacOS();
    private static int DirectoryFlag => Darwin ? 0x100000 : 0x10000;
    private static int NoFollow => Darwin ? 0x100 : 0x20000;
    private static int NonBlocking => Darwin ? 0x4 : 0x800;
    private static int CloseOnExec => Darwin ? 0x1000000 : 0x80000;
    private static int AtNoFollow => Darwin ? 0x20 : 0x100;
    private static int AtRemoveDirectory => Darwin ? 0x80 : 0x200;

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

            var canonical = ReadDirectoryPath(directory, absolute);
            using var current = OpenDirectory(canonical);
            if (!StatusOf(current, canonical).IsSameFile(status))
                throw WindowsProjectIdentity.Error("ConcurrentChange", "Directory identity changed during canonicalization", absolute);
            return (directory, new(Path.TrimEndingDirectorySeparator(canonical), status.FileIdentity));
        }
        catch { directory.Dispose(); throw; }
    }

    private static unsafe string ReadDirectoryPath(SafeFileHandle directory, string path)
    {
        Span<byte> bytes = stackalloc byte[1024];
        fixed (byte* buffer = bytes)
        {
            if (GetDirectoryPath(Descriptor(directory), buffer, bytes.Length) != 0)
                throw Failure(path, Marshal.GetLastPInvokeError());
        }
        int end = bytes.IndexOf((byte)0);
        if (end <= 0) throw Failure(path, 22);
        return StrictUtf8.GetString(bytes[..end]);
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

    internal static FileStream OpenRead(SafeFileHandle parent, string leaf, string path, bool shareRead = true)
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
            if (shareRead) Lock(handle, path, shared: true);
            AssertNoResourceFork(handle, path);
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
        return Walk(new SafeFileHandle(descriptor, ownsHandle: true), "/", absolute, create);
    }

    internal static SafeFileHandle OpenOwnedParent(WindowsProjectIdentity owner, string path, bool create = false)
    {
        var root = owner.Value.CanonicalRoot;
        if (!TransactionFiles.IsBelow(path, root))
            throw WindowsProjectIdentity.Error("UnsafePath", "Publication is outside its owned directory", path);
        int descriptor = OpenAt(Descriptor(owner.Handle), ".", DirectoryFlag | NoFollow | CloseOnExec, 0);
        if (descriptor < 0) throw Failure(root, Marshal.GetLastPInvokeError());
        var relative = Path.GetDirectoryName(path)![root.Length..];
        return Walk(new SafeFileHandle(descriptor, ownsHandle: true), root, relative, create);
    }

    private static SafeFileHandle Walk(SafeFileHandle current, string traversed, string relative, bool create)
    {
        try
        {
            foreach (var component in relative.Split('/', StringSplitOptions.RemoveEmptyEntries))
            {
                traversed = Path.Combine(traversed, component);
                int descriptor = OpenAt(Descriptor(current), component, DirectoryFlag | NoFollow | CloseOnExec, 0);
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

    internal static FileStream CreateExclusive(SafeFileHandle parent, string leaf, string path)
    {
        int descriptor = CreateExclusiveAt(Descriptor(parent), leaf);
        if (descriptor < 0) throw Failure(path, Marshal.GetLastPInvokeError());
        var handle = new SafeFileHandle(descriptor, ownsHandle: true);
        try { return new FileStream(handle, FileAccess.ReadWrite, 65536); }
        catch { handle.Dispose(); throw; }
    }

    internal static void CopyMode(SafeFileHandle source, SafeFileHandle destination, string path) =>
        SetMode(destination, StatusOf(source, path).Mode, path);

    internal static bool IsExecutable(string path)
    {
        var target = File.ResolveLinkTarget(path, returnFinalTarget: true)?.FullName ?? path;
        var absolute = NormalizeSystemPath(target);
        using var parent = OpenParent(absolute);
        return ReadEntry(parent, Path.GetFileName(absolute), absolute) is { IsRegular: true } && Access(absolute, 1) == 0;
    }

    internal static IDisposable AcquireLease(string key, WindowsProjectIdentity? owner)
    {
        if (owner is not null)
        {
            int descriptor = OpenAt(Descriptor(owner.Handle), ".", DirectoryFlag | NoFollow | CloseOnExec, 0);
            if (descriptor < 0) throw Failure(owner.Value.CanonicalRoot, Marshal.GetLastPInvokeError());
            var handle = new SafeFileHandle(descriptor, ownsHandle: true);
            try { Lock(handle, owner.Value.CanonicalRoot); return handle; }
            catch { handle.Dispose(); throw; }
        }

        // A named lock for configuration creation must be available before the
        // target directory exists. Use a single private, per-user namespace
        // independent of HOME, TMPDIR or either ModpackTools state override.
        var temporary = NormalizeSystemPath("/tmp");
        uint uid = GetEffectiveUserId();
        var directory = Path.Combine(temporary, ".modpacktools-locks-" + uid.ToString(System.Globalization.CultureInfo.InvariantCulture));
        if (!Directory.Exists(directory)) _ = TryCreateDirectory(directory);
        using var root = OpenDirectory(directory);
        var status = StatusOf(root, directory);
        if (status.User != uid || (status.Mode & OrdinaryPermissions) != PrivateDirectoryMode)
            throw WindowsProjectIdentity.Error("LeaseFailed", "The POSIX lock namespace is not private to this user", directory);

        var name = Source.TextHash.Compute(key) + ".lock";
        var path = Path.Combine(directory, name);
        if (ReadEntry(root, name, path) is null)
        {
            try { using var created = CreateExclusive(root, name, path); }
            catch (IOException) when (ReadEntry(root, name, path) is { IsRegular: true }) { }
        }
        var file = OpenRead(root, name, path, shareRead: false);
        try
        {
            var identity = StatusOf(file.SafeFileHandle, path);
            if (identity.User != uid || identity.Size != 0 || (identity.Mode & 0x3f) != 0)
                throw WindowsProjectIdentity.Error("LeaseFailed", "The POSIX lock file is not privately owned", path);
            Lock(file.SafeFileHandle, path);
            return file;
        }
        catch { file.Dispose(); throw; }
    }

    private static void Lock(SafeFileHandle handle, string path, bool shared = false)
    {
        const int share = 1, exclusive = 2, nonBlocking = 4;
        while (Flock(Descriptor(handle), (shared ? share : exclusive) | nonBlocking) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == 4) continue;
            if (error == (Darwin ? 35 : 11))
            {
                if (shared) throw new IOException("File is in use: " + path);
                throw WindowsProjectIdentity.Error("Busy", "Another operation owns this project transaction", path);
            }
            throw Failure(path, error);
        }
    }

    internal static void SetMode(SafeFileHandle handle, uint mode, string path)
    {
        if (FChmod(Descriptor(handle), mode & OrdinaryPermissions) != 0)
            throw Failure(path, Marshal.GetLastPInvokeError());
    }

    internal static void Publish(SafeFileHandle parent, string from, string to, string path, bool overwrite,
        EntryStatus source)
    {
        var entry = ReadEntry(parent, to, path);
        if (entry is { IsDirectory: true }) throw UnsupportedType(path);
        if (entry is not null && overwrite && OperatingSystem.IsMacOS())
        {
            using var currentDestination = OpenRead(parent, to, path);
        }
        AssertParent(parent, path);
        if (ReadEntry(parent, from, path) is not { IsRegular: true } current || !current.IsSameFile(source))
            throw WindowsProjectIdentity.Error("ConcurrentChange", "Publication temporary identity changed", path);
        Rename(parent, from, parent, to, path, overwrite);
    }

    internal static void Rename(SafeFileHandle sourceParent, string from, SafeFileHandle destinationParent,
        string to, string path, bool overwrite)
    {
        int source = Descriptor(sourceParent), destination = Descriptor(destinationParent);
        int result = overwrite ? RenameAt(source, from, destination, to)
            : Darwin ? DarwinRenameAtExclusive(source, from, destination, to, 4)
            : LinuxRenameAtExclusive(source, from, destination, to, 1);
        if (result != 0) throw Failure(path, Marshal.GetLastPInvokeError());
    }

    internal static void DeleteFile(SafeFileHandle parent, string leaf, string path)
    {
        var entry = ReadEntry(parent, leaf, path);
        if (entry is null) return;
        if (!entry.Value.IsRegular) throw UnsupportedType(path);
        if (OperatingSystem.IsMacOS())
        {
            using var current = OpenRead(parent, leaf, path);
        }
        AssertParent(parent, path);
        if (UnlinkAt(Descriptor(parent), leaf, 0) != 0 && Marshal.GetLastPInvokeError() != Missing)
            throw Failure(path, Marshal.GetLastPInvokeError());
    }

    internal static void DeleteEmptyDirectory(WindowsProjectIdentity owner, string path)
    {
        using var parent = OpenOwnedParent(owner, path);
        var leaf = Path.GetFileName(path);
        if (ReadEntry(parent, leaf, path) is { IsDirectory: true } directory)
            RemoveDirectory(parent, leaf, path, directory, allowNotEmpty: true);
    }

    internal static void DeleteOwnedTree(string path, int maximumEntries)
    {
        using var parent = OpenParent(path);
        var leaf = Path.GetFileName(path);
        if (ReadEntry(parent, leaf, path) is not { IsDirectory: true } root) throw UnsupportedType(path);

        var pending = new Stack<CleanupDirectory>();
        int entries = 0;
        try
        {
            Push(parent, leaf, path, root);
            while (pending.TryPeek(out var current))
            {
                if (!current.Children.MoveNext())
                {
                    RemoveDirectory(current.Parent, current.Leaf, current.Path, current.Identity, allowNotEmpty: false);
                    pending.Pop().Dispose();
                    continue;
                }

                var name = current.Children.Current;
                var childPath = Path.Combine(current.Path, name);
                if (++entries > maximumEntries)
                    throw new DomainException("Transaction.ResourceLimit", "Owned-tree cleanup exceeds its entry quota",
                        "use an explicit bounded cleanup quota", "LimitsExceeded", childPath);
                var child = ReadEntry(current.Handle, name, childPath, allowLink: true);
                if (child is { IsDirectory: true } directory) Push(current.Handle, name, childPath, directory);
                else if (child is not null && UnlinkAt(Descriptor(current.Handle), name, 0) != 0
                    && Marshal.GetLastPInvokeError() != Missing)
                    throw Failure(childPath, Marshal.GetLastPInvokeError());
            }
        }
        finally
        {
            while (pending.TryPop(out var opened)) opened.Dispose();
        }

        void Push(SafeFileHandle directory, string name, string fullPath, EntryStatus expected)
        {
            int descriptor = OpenAt(Descriptor(directory), name, DirectoryFlag | NoFollow | CloseOnExec, 0);
            if (descriptor < 0) throw Failure(fullPath, Marshal.GetLastPInvokeError());
            var handle = new SafeFileHandle(descriptor, ownsHandle: true);
            try
            {
                if (!StatusOf(handle, fullPath).IsSameFile(expected))
                    throw WindowsProjectIdentity.Error("ConcurrentChange", "Cleanup directory identity changed", fullPath);
                pending.Push(new(directory, name, fullPath, expected, handle, Enumerate(handle, fullPath).GetEnumerator()));
            }
            catch { handle.Dispose(); throw; }
        }
    }

    private static void RemoveDirectory(SafeFileHandle parent, string leaf, string path, EntryStatus expected, bool allowNotEmpty)
    {
        var current = ReadEntry(parent, leaf, path);
        if (current is null) return;
        if (!current.Value.IsDirectory || !current.Value.IsSameFile(expected))
            throw WindowsProjectIdentity.Error("ConcurrentChange", "Cleanup directory identity changed", path);
        if (UnlinkAt(Descriptor(parent), leaf, AtRemoveDirectory) != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error != Missing && !(allowNotEmpty && (error == Exists || error == (Darwin ? 66 : 39))))
                throw Failure(path, error);
        }
    }

    internal static IEnumerable<string> Enumerate(SafeFileHandle directory, string path)
    {
        int descriptor = OpenAt(Descriptor(directory), ".", DirectoryFlag | NoFollow | CloseOnExec, 0);
        if (descriptor < 0) throw Failure(path, Marshal.GetLastPInvokeError());
        nint stream = OpenDirectoryStream(descriptor);
        if (stream == 0)
        {
            int error = Marshal.GetLastPInvokeError();
            using var invalid = new SafeFileHandle(descriptor, ownsHandle: true);
            throw Failure(path, error);
        }

        try
        {
            while (true)
            {
                nint entry = ReadDirectoryStream(stream);
                if (entry == 0)
                {
                    int error = Marshal.GetLastPInvokeError();
                    if (error != 0) throw Failure(path, error);
                    yield break;
                }
                var name = ReadName(entry, path);
                if (name is not ("." or "..")) yield return name;
            }
        }
        finally { _ = CloseDirectoryStream(stream); }
    }

    private static unsafe string ReadName(nint entry, string path)
    {
        int start = Darwin ? 21 : 19;
        int length = (ushort)Marshal.ReadInt16(entry, 16) - start;
        if (length <= 0 || length > 1024) throw Failure(path, 22);
        var bytes = new ReadOnlySpan<byte>((void*)(entry + start), length);
        int end = bytes.IndexOf((byte)0);
        if (end <= 0) throw Failure(path, 22);
        try { return StrictUtf8.GetString(bytes[..end]); }
        catch (DecoderFallbackException)
        { throw WindowsProjectIdentity.Error("UnsafePath", "File names must be representable as UTF-8", path); }
    }

    private sealed record CleanupDirectory(SafeFileHandle Parent, string Leaf, string Path, EntryStatus Identity,
        SafeFileHandle Handle, IEnumerator<string> Children) : IDisposable
    {
        public void Dispose()
        {
            Children.Dispose();
            Handle.Dispose();
        }
    }

    internal static void AssertParent(SafeFileHandle parent, string path)
    {
        using var current = OpenParent(path);
        if (!StatusOf(current, path).IsSameFile(StatusOf(parent, path)))
            throw WindowsProjectIdentity.Error("ConcurrentChange", "Publication parent identity changed", path);
    }

    internal static void AssertStreamBytes(SafeFileHandle file, long maximum, string path)
    {
        var status = StatusOf(file, path);
        if (!status.IsRegular && !status.IsDirectory) throw UnsupportedType(path);
        if (status.IsRegular && status.Size > maximum)
            throw new DomainException("Transaction.ResourceLimit", "File data exceeds the copy byte quota",
                "use an explicit bounded byte quota", "LimitsExceeded", path);
        if (status.IsRegular) AssertNoResourceFork(file, path);
    }

    private static void AssertNoResourceFork(SafeFileHandle file, string path)
    {
        if (OperatingSystem.IsMacOS())
        {
            // A resource fork is a separate data stream. A raw POSIX byte
            // copy cannot preserve it, and managed package hashes do not own it.
            if (GetDarwinAttribute(Descriptor(file), "com.apple.ResourceFork", 0, 0, 0, 0) >= 0)
                throw WindowsProjectIdentity.Error("UnexpectedStream", "The file has an unsupported resource fork", path);
            int error = Marshal.GetLastPInvokeError();
            if (error is not (93 or 45)) // ENOATTR or ENOTSUP
                throw WindowsProjectIdentity.Error("StreamMetadataReadFailed", "File data streams could not be verified",
                    path, new Win32Exception(error).Message);
        }
    }

    internal static EntryStatus StatusOf(SafeFileHandle handle, string path)
    {
        if (Darwin)
        {
            if (DarwinStat(Descriptor(handle), out var status) == 0)
                return new((uint)status.Device, status.Inode, status.Mode, status.User, status.Size);
        }
        else if (LinuxStat(Descriptor(handle), out var status) == 0)
            return new(status.Device, status.Inode, status.Mode, status.User, status.Size);

        throw Failure(path, Marshal.GetLastPInvokeError());
    }

    internal static EntryStatus? ReadEntry(SafeFileHandle parent, string leaf, string path, bool allowLink = false)
    {
        EntryStatus status;
        int result;
        if (Darwin)
        {
            result = DarwinStatAt(Descriptor(parent), leaf, out var value, AtNoFollow);
            status = new((uint)value.Device, value.Inode, value.Mode, value.User, value.Size);
        }
        else
        {
            result = LinuxStatAt(Descriptor(parent), leaf, out var value, AtNoFollow);
            status = new(value.Device, value.Inode, value.Mode, value.User, value.Size);
        }
        if (result != 0)
        {
            int error = Marshal.GetLastPInvokeError();
            if (error == Missing) return null;
            throw Failure(path, error);
        }
        if ((status.Mode & TypeMask) == LinkType)
        {
            if (allowLink) return status;
            throw WindowsProjectIdentity.Error("LinkedPath", "Transaction paths must not traverse symbolic links", path);
        }
        if (!status.IsRegular && !status.IsDirectory) throw UnsupportedType(path);
        return status;
    }

    internal readonly record struct EntryStatus(ulong Device, ulong Inode, uint Mode, uint User, long Size)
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
        [FieldOffset(28)] public uint User;
        [FieldOffset(48)] public long Size;
    }

    [StructLayout(LayoutKind.Explicit, Size = 144)]
    private struct DarwinStatus
    {
        [FieldOffset(0)] public int Device;
        [FieldOffset(4)] public ushort Mode;
        [FieldOffset(8)] public ulong Inode;
        [FieldOffset(16)] public uint User;
        [FieldOffset(96)] public long Size;
    }

    [LibraryImport("libc", EntryPoint = "openat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int OpenAt(int directory, string path, int flags, uint mode);
    [LibraryImport("ModpackTools.Posix", EntryPoint = "ModpackTools_CreateExclusiveAt", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int CreateExclusiveAt(int directory, string leaf);
    [LibraryImport("ModpackTools.Posix", EntryPoint = "ModpackTools_GetDirectoryPath", SetLastError = true)]
    private static unsafe partial int GetDirectoryPath(int directory, byte* path, int capacity);
    [LibraryImport("libc", EntryPoint = "mkdirat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int MakeDirectoryAt(int directory, string path, uint mode);
    [LibraryImport("libc", EntryPoint = "renameat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int RenameAt(int source, string from, int destination, string to);
    [LibraryImport("libc", EntryPoint = "renameat2", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LinuxRenameAtExclusive(int source, string from, int destination, string to, uint flags);
    [LibraryImport("libc", EntryPoint = "renameatx_np", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int DarwinRenameAtExclusive(int source, string from, int destination, string to, uint flags);
    [LibraryImport("libc", EntryPoint = "unlinkat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int UnlinkAt(int directory, string path, int flags);
    [LibraryImport("libc", EntryPoint = "fdopendir", SetLastError = true)]
    private static partial nint OpenDirectoryStream(int descriptor);
    [LibraryImport("libc", EntryPoint = "readdir", SetLastError = true)]
    private static partial nint ReadDirectoryStream(nint stream);
    [LibraryImport("libc", EntryPoint = "closedir")]
    private static partial int CloseDirectoryStream(nint stream);
    [LibraryImport("libc", EntryPoint = "fchmod", SetLastError = true)]
    private static partial int FChmod(int descriptor, uint mode);
    [LibraryImport("libc", EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Access(string path, int mode);
    [LibraryImport("libc", EntryPoint = "geteuid")]
    private static partial uint GetEffectiveUserId();
    [LibraryImport("libc", EntryPoint = "flock", SetLastError = true)]
    private static partial int Flock(int descriptor, int operation);
    [LibraryImport("libc", EntryPoint = "fgetxattr", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial nint GetDarwinAttribute(int descriptor, string name, nint value, nuint size, uint position, int options);
    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int LinuxStat(int descriptor, out LinuxStatus status);
    [LibraryImport("libc", EntryPoint = "fstatat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int LinuxStatAt(int directory, string path, out LinuxStatus status, int flags);
    [LibraryImport("libc", EntryPoint = "fstat", SetLastError = true)]
    private static partial int DarwinStat(int descriptor, out DarwinStatus status);
    [LibraryImport("libc", EntryPoint = "fstatat", SetLastError = true, StringMarshalling = StringMarshalling.Utf8)]
    private static partial int DarwinStatAt(int directory, string path, out DarwinStatus status, int flags);
}
