using System.Buffers;
using System.Security.Cryptography;

namespace ModpackTools.Core.Transactions;

internal static class TransactionFiles
{
    public static string Within(string root, string relative)
    {
        var normalized = relative?.Replace('\\', '/');
        if (string.IsNullOrEmpty(normalized) || Path.IsPathRooted(normalized) || normalized.Contains(':')
            || normalized.Split('/').Any(part => part.Length == 0 || part is "." or ".." || part.EndsWith('.') || part.EndsWith(' ')
                || StringComparer.InvariantCultureIgnoreCase.Equals(part, ".git")))
            throw WindowsProjectIdentity.Error("UnsafePath", "Transaction relative path is unsafe", relative);
        var absoluteRoot = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var path = Path.GetFullPath(Path.Combine(absoluteRoot, normalized));
        if (!IsBelow(path, absoluteRoot))
            throw WindowsProjectIdentity.Error("UnsafePath", "Transaction path escapes its owned root", relative);
        WindowsProjectIdentity.GuardAncestors(path); return path;
    }

    internal static FileStream OpenRead(string path)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
            return PosixFileSystem.OpenRead(path);
        return new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read, 65536, FileOptions.SequentialScan);
    }

    internal static Stream OpenSeekableRead(string path, long maximumBytes, bool defaultStreamOnly = false)
    {
        var file = OpenRead(path);
        try
        {
            WindowsProjectIdentity.AssertStreamBytes(file.SafeFileHandle, maximumBytes, path, defaultStreamOnly);
            return OperatingSystem.IsWindows() ? file : new PositionalReadStream(file);
        }
        catch
        {
            file.Dispose();
            throw;
        }
    }

    internal static void EnsureDirectory(string path)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            using var directory = PosixFileSystem.OpenDirectory(path, create: true);
            return;
        }
        WindowsProjectIdentity.GuardAncestors(path);
        Directory.CreateDirectory(path);
        WindowsProjectIdentity.GuardAncestors(path);
    }

    public static string? Hash(string path, long maximumBytes, CancellationToken cancellation = default)
    {
        WindowsProjectIdentity.GuardAncestors(path);
        FileAttributes attributes;
        try { attributes = File.GetAttributes(path); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        if ((attributes & FileAttributes.Directory) != 0) throw WindowsProjectIdentity.Error("UnsupportedTopology", "A transaction file path is occupied by a directory", path);
        using var file = OpenRead(path);
        return ReadHash(file, path, maximumBytes, cancellation);
    }

    private static string ReadHash(Stream file, string path, long maximumBytes, CancellationToken cancellation)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        var buffer = ArrayPool<byte>.Shared.Rent(65536); long bytes = 0;
        try
        {
            int read;
            while ((read = file.Read(buffer, 0, 65536)) != 0)
            {
                cancellation.ThrowIfCancellationRequested();
                if (read > maximumBytes - bytes) throw Limit(path);
                bytes += read; hash.AppendData(buffer.AsSpan(0, read));
            }
            cancellation.ThrowIfCancellationRequested(); return Convert.ToHexString(hash.GetHashAndReset());
        }
        finally { ArrayPool<byte>.Shared.Return(buffer); }
    }

    public static void CopyVerified(string source, string destination, string expectedHash, long maximumBytes,
        CancellationToken cancellation, string? publicationTemporary = null, WindowsProjectIdentity? destinationOwner = null,
        bool durable = false, string? destinationHash = null)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            CopyVerifiedPosix(source, destination, expectedHash, maximumBytes, cancellation, publicationTemporary, destinationOwner, durable, destinationHash);
            return;
        }
        WindowsProjectIdentity.GuardAncestors(source); WindowsProjectIdentity.GuardAncestors(destination);
        var parent = Path.GetDirectoryName(destination)!; Directory.CreateDirectory(parent); WindowsProjectIdentity.GuardAncestors(parent);
        var temporary = publicationTemporary ?? Path.Combine(parent, ".modpacktools-" + Guid.NewGuid().ToString("N") + ".tmp");
        if (!StringComparer.OrdinalIgnoreCase.Equals(Path.GetDirectoryName(temporary), parent)) throw WindowsProjectIdentity.Error("UnsafePath", "Publication temporary is not adjacent to its destination", temporary);
        WindowsProjectIdentity.GuardAncestors(temporary);
        var owned = false;
        try
        {
            using (var input = OpenRead(source))
            {
                cancellation.ThrowIfCancellationRequested();
                if (input.Length > maximumBytes) throw Limit(source);
                WindowsProjectIdentity.AssertStreamBytes(input.SafeFileHandle, maximumBytes, source);
                // Reserve with CreateNew before invoking the OS copy. File.Copy
                // preserves Windows data streams/attributes that a byte loop drops.
                using (new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)) owned = true;
                File.Copy(source, temporary, overwrite: true);
                if (!StringComparer.Ordinal.Equals(Hash(temporary, maximumBytes, cancellation), expectedHash))
                    throw WindowsProjectIdentity.Error("ConcurrentChange", "Copy source differs from its protected hash", source);
            }
            cancellation.ThrowIfCancellationRequested(); WindowsProjectIdentity.GuardAncestors(destination);
            if (destinationOwner is not null)
            {
                destinationOwner.AssertCurrent();
                if (Hash(destination, maximumBytes, cancellation) != destinationHash) throw DestinationChanged(destination);
            }
            File.Move(temporary, destination, overwrite: destinationOwner is null || destinationHash is not null);
            owned = false;
        }
        finally
        {
            if (owned) DeleteOwnedFile(temporary);
        }
    }

    private static void CopyVerifiedPosix(string source, string destination, string expectedHash, long maximumBytes,
        CancellationToken cancellation, string? publicationTemporary, WindowsProjectIdentity? destinationOwner, bool durable,
        string? destinationHash)
    {
        destinationOwner?.AssertCurrent();
        var parentPath = Path.GetDirectoryName(destination)!;
        var temporary = publicationTemporary ?? Path.Combine(parentPath, ".modpacktools-" + Guid.NewGuid().ToString("N") + ".tmp");
        if (!string.Equals(Path.GetDirectoryName(temporary), parentPath, PathComparison))
            throw WindowsProjectIdentity.Error("UnsafePath", "Publication temporary is not adjacent to its destination", temporary);

        using var parent = destinationOwner is null ? PosixFileSystem.OpenParent(destination, create: true)
            : PosixFileSystem.OpenOwnedParent(destinationOwner, destination, create: true);
        using var input = OpenRead(source);
        cancellation.ThrowIfCancellationRequested();
        if (input.Length > maximumBytes) throw Limit(source);

        var leaf = Path.GetFileName(temporary);
        bool owned = false;
        Exception? failure = null;
        try
        {
            PosixFileSystem.EntryStatus temporaryIdentity;
            using (var output = PosixFileSystem.CreateExclusive(parent, leaf, temporary))
            {
                owned = true;
                var buffer = ArrayPool<byte>.Shared.Rent(65536);
                try
                {
                    long bytes = 0;
                    int count;
                    while ((count = input.Read(buffer, 0, 65536)) != 0)
                    {
                        cancellation.ThrowIfCancellationRequested();
                        if (count > maximumBytes - bytes) throw Limit(source);
                        bytes += count;
                        output.Write(buffer, 0, count);
                    }
                }
                finally { ArrayPool<byte>.Shared.Return(buffer); }

                PosixFileSystem.CopyMode(input.SafeFileHandle, output.SafeFileHandle, temporary);
                // Disposable staging copies need no disk sync. Recovery backups
                // and protected writes do, before their journal advances.
                output.Flush(flushToDisk: durable || destinationOwner is not null);
                temporaryIdentity = PosixFileSystem.StatusOf(output.SafeFileHandle, temporary);
                using var readback = new PositionalReadStream(output);
                if (!StringComparer.Ordinal.Equals(ReadHash(readback, temporary, maximumBytes, cancellation), expectedHash))
                    throw WindowsProjectIdentity.Error("ConcurrentChange", "Copy source differs from its protected hash", source);
            }

            cancellation.ThrowIfCancellationRequested();
            var destinationLeaf = Path.GetFileName(destination);
            if (destinationOwner is not null)
            {
                destinationOwner.AssertCurrent();
                string? currentHash = null;
                if (PosixFileSystem.ReadEntry(parent, destinationLeaf, destination) is not null)
                {
                    if (destinationHash is null) throw DestinationChanged(destination);
                    using var current = PosixFileSystem.OpenRead(parent, destinationLeaf, destination);
                    currentHash = ReadHash(current, destination, maximumBytes, cancellation);
                }
                if (currentHash != destinationHash) throw DestinationChanged(destination);
            }
            PosixFileSystem.Publish(parent, leaf, destinationLeaf, destination,
                overwrite: destinationOwner is null || destinationHash is not null, temporaryIdentity);
            owned = false;
        }
        catch (Exception error) { failure = error; throw; }
        finally
        {
            if (owned)
            {
                try { PosixFileSystem.DeleteFile(parent, leaf, temporary); }
                catch (Exception error) when (failure is not null && error is (IOException or UnauthorizedAccessException or DomainException))
                { failure.Data["Transaction.TemporaryCleanupFailure"] = temporary + ": " + error.Message; }
            }
        }
    }

    internal static StringComparison PathComparison =>
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    public static bool IsBelow(string path, string root)
    {
        var directory = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        var absolute = Path.TrimEndingDirectorySeparator(Path.GetFullPath(path));
        var prefix = Path.EndsInDirectorySeparator(directory) ? directory : directory + Path.DirectorySeparatorChar;
        return !string.Equals(absolute, directory, PathComparison) && absolute.StartsWith(prefix, PathComparison);
    }

    public static string PublicationRelative(string relative, string transactionId, int index, bool rollback)
    {
        var parent = Path.GetDirectoryName(relative.Replace('/', Path.DirectorySeparatorChar));
        var filename = ".modpacktools-" + transactionId + (rollback ? "-rollback-" : "-commit-") + index.ToString(System.Globalization.CultureInfo.InvariantCulture) + ".tmp";
        return string.IsNullOrEmpty(parent) ? filename : Path.Combine(parent, filename).Replace('\\', '/');
    }

    // Only called after validating the workspace owner record and containment.
    // Delete reparse entries themselves; never enumerate through them.
    public static void DeleteOwnedTree(string home, string workspace, int maximumEntries)
    {
        if (!IsBelow(workspace, home)) throw WindowsProjectIdentity.Error("UnsafePath", "Workspace is outside the transaction home", workspace);
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            PosixFileSystem.DeleteOwnedTree(workspace, maximumEntries);
            return;
        }
        WindowsProjectIdentity.GuardAncestors(workspace);
        var stack = new Stack<(string Path, bool Visited)>(); stack.Push((workspace, false)); var entries = 0;
        while (stack.TryPop(out var current))
        {
            if (current.Visited) { Directory.Delete(current.Path); continue; }
            if (++entries > maximumEntries) throw Limit(current.Path);
            stack.Push((current.Path, true));
            foreach (var entry in new DirectoryInfo(current.Path).EnumerateFileSystemInfos())
            {
                if (++entries > maximumEntries) throw Limit(entry.FullName);
                if ((entry.Attributes & FileAttributes.ReparsePoint) != 0)
                { if ((entry.Attributes & FileAttributes.Directory) != 0) Directory.Delete(entry.FullName); else File.Delete(entry.FullName); }
                else if (entry is DirectoryInfo) stack.Push((entry.FullName, false));
                else DeleteOwnedFile(entry.FullName);
            }
        }
    }
    internal static void DeleteOwnedFile(string path, WindowsProjectIdentity? owner = null)
    {
        if (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS())
        {
            using var parent = owner is null ? PosixFileSystem.OpenParent(path) : PosixFileSystem.OpenOwnedParent(owner, path);
            PosixFileSystem.DeleteFile(parent, Path.GetFileName(path), path);
            return;
        }
        if (!File.Exists(path)) return;
        var attributes = File.GetAttributes(path);
        if ((attributes & FileAttributes.ReadOnly) != 0) File.SetAttributes(path, attributes & ~FileAttributes.ReadOnly);
        File.Delete(path);
    }
    private static DomainException Limit(string path) => new("Transaction.ResourceLimit", "Transaction file IO exceeds its resource quota", "use explicit bounded transaction quotas", "LimitsExceeded", path);
    private static DomainException DestinationChanged(string path) =>
        WindowsProjectIdentity.Error("ConcurrentChange", "A destination changed before publication", path);
}
