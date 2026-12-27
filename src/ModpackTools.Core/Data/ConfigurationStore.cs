using System.Collections.Immutable;
using System.Security.Cryptography;
using System.Text;
using Microsoft.Win32.SafeHandles;
using ModpackTools.Core.Source;
using ModpackTools.Core.Transactions;

namespace ModpackTools.Core.Data;

public enum ConfigurationSetting { Root, Packwiz }
public sealed record ConfigurationWriteRequest(ConfigurationSetting Setting, string Value);
public sealed record ConfigurationWritePreview(string Value, string Path, string? BeforeHash, string AfterHash);
public sealed record ConfigurationWriteResult(string Value, string Path, string Hash);

public sealed record ConfigurationObservation(ProjectPhysicalIdentity Directory, string? Hash);

public static class ConfigurationStore
{
    private const int MaximumBytes = 8 * 1024 * 1024;
    public static ConfigurationObservation Observe(string configurationDirectory)
    {
        var directory = ProjectTransaction.CanonicalFutureDirectory(configurationDirectory);
        using var identity = WindowsProjectIdentity.Open(directory);
        var captured = Capture(Path.Combine(directory, "config.psd1"));
        identity.AssertCurrent();
        return new(identity.Value, captured.Hash);
    }

    public static async Task<ConfigurationWriteResult> SetAsync(string configurationDirectory, ConfigurationWriteRequest request,
        CancellationToken cancellation = default, Func<ConfigurationWritePreview, CancellationToken, ValueTask>? prepareOutput = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (!Enum.IsDefined(request.Setting) || request.Value is null || request.Value.Length > 32767)
            throw new DomainException("Configuration.InvalidRequest", "Configuration write requires a supported setting and bounded value", "choose root or packwiz and a valid path");
        return await WriteAsync(configurationDirectory, entries =>
        {
            if (request.Setting == ConfigurationSetting.Root)
            {
                var root = ResolveRoot(request.Value);
                return (entries.SetItem("Root", new PsdString(root)), root);
            }
            if (request.Value.Equals("auto", StringComparison.OrdinalIgnoreCase))
                return (entries.Remove("PackwizPath"), "auto");

            var tool = ResolvePackwiz(request.Value, requireExecutable: false);
            return (entries.SetItem("PackwizPath", new PsdString(tool)), tool);
        }, cancellation, prepareOutput).ConfigureAwait(false);
    }

    public static Task<ConfigurationWriteResult> InitializeAsync(string configurationDirectory, string root, string? packwizPath = null,
        CancellationToken cancellation = default, Func<ConfigurationWritePreview, CancellationToken, ValueTask>? prepareOutput = null)
    {
        ArgumentNullException.ThrowIfNull(root);
        if (root.Length > 32767 || packwizPath is { Length: > 32767 })
            throw new DomainException("Configuration.InvalidRequest", "Initial configuration requires bounded paths", "choose a project root and optional Packwiz executable");
        return WriteAsync(configurationDirectory, entries =>
        {
            var value = ResolveRoot(root);
            var next = entries.SetItem("Root", new PsdString(value));
            next = packwizPath is null ? next.Remove("PackwizPath")
                : next.SetItem("PackwizPath", new PsdString(ResolvePackwiz(packwizPath, requireExecutable: true)));
            return (next, value);
        }, cancellation, prepareOutput);
    }

    private static string ResolveRoot(string value)
    {
        var path = Path.GetFullPath(value);
        if (!Directory.Exists(path))
            throw new DomainException("Configuration.InvalidRoot", $"Modpack root '{path}' does not exist or is not a directory",
                "modpack config set root <existing-directory>", "ObjectNotFound", path);
        return path;
    }

    private static string ResolvePackwiz(string value, bool requireExecutable)
    {
        var path = Path.GetFullPath(value);
        if (!File.Exists(path))
            throw new DomainException("Configuration.InvalidPackwizPath", $"Packwiz executable '{path}' does not exist",
                "modpack config set packwiz <existing-executable>", "ObjectNotFound", path);
        if (requireExecutable && (OperatingSystem.IsLinux() || OperatingSystem.IsMacOS()) && !PosixFileSystem.IsExecutable(path))
            throw new DomainException("Configuration.InvalidPackwizPath", $"Packwiz file '{path}' is not executable",
                "choose an executable Packwiz file", "PermissionDenied", path);
        return path;
    }

    private static async Task<ConfigurationWriteResult> WriteAsync(string configurationDirectory,
        Func<ImmutableDictionary<string, PsdValue>, (ImmutableDictionary<string, PsdValue> Entries, string Value)> edit,
        CancellationToken cancellation, Func<ConfigurationWritePreview, CancellationToken, ValueTask>? prepareOutput)
    {
        cancellation.ThrowIfCancellationRequested();
        var directory = ProjectTransaction.CanonicalFutureDirectory(configurationDirectory);
        // Use the canonical namespace even before directory creation, so creation
        // does not change the mutex name between concurrent initial writers.
        var path = System.IO.Path.Combine(directory, "config.psd1");
        await using var lease = await Acquire(directory, path).ConfigureAwait(false);
        WindowsProjectIdentity? identity = null; SafeFileHandle? parent = null;
        string? temporary = null; var owned = false; Exception? failure = null;
        try
        {
            if (Directory.Exists(directory)) identity = WindowsProjectIdentity.Open(directory);
            var captured = Capture(path);
            var (entries, value) = edit(captured.Data.Entries);
            var text = PsdDataWriter.Write(new(entries), 4 * 1024 * 1024); var encoding = new UTF8Encoding(false, true);
            if (encoding.GetByteCount(text) > MaximumBytes) throw new DomainException("Configuration.OutputLimit", "Configuration exceeds its output quota", "reduce configuration data", "LimitsExceeded", path);
            var bytes = encoding.GetBytes(text); var hash = Convert.ToHexString(SHA256.HashData(bytes));
            if (prepareOutput is not null) await prepareOutput(new(value, path, captured.Hash, hash), cancellation).ConfigureAwait(false);
            cancellation.ThrowIfCancellationRequested();
            TransactionFiles.EnsureDirectory(directory); identity ??= WindowsProjectIdentity.Open(directory); identity.AssertCurrent();
            WindowsProjectIdentity.GuardAncestors(path);
            temporary = System.IO.Path.Combine(directory, ".config-" + Guid.NewGuid().ToString("N") + ".tmp");
            var leaf = Path.GetFileName(temporary);
            if (!OperatingSystem.IsWindows()) parent = PosixFileSystem.OpenOwnedParent(identity, path);
            PosixFileSystem.EntryStatus? temporaryIdentity = null;
            using (var output = parent is null
                ? new FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.WriteThrough)
                : PosixFileSystem.CreateExclusive(parent, leaf, temporary))
            {
                owned = true;
                output.Write(bytes);
                if (parent is not null)
                {
                    if (captured.Hash is not null && PosixFileSystem.ReadEntry(parent, "config.psd1", path) is { } previous)
                        PosixFileSystem.SetMode(output.SafeFileHandle, previous.Mode, temporary);
                    temporaryIdentity = PosixFileSystem.StatusOf(output.SafeFileHandle, temporary);
                }
                output.Flush(flushToDisk: true);
            }
            cancellation.ThrowIfCancellationRequested(); identity.AssertCurrent();
            if (TransactionFiles.Hash(path, MaximumBytes, cancellation) != captured.Hash)
                throw new DomainException("Configuration.Changed", "Configuration changed during preparation; nothing was replaced", "review the external edit and retry", "ResourceBusy", path);
            // Existing-file replacement retains Windows destination metadata;
            // initial publication must never overwrite a competing first writer.
            if (parent is not null)
                PosixFileSystem.Publish(parent, leaf, "config.psd1", path, overwrite: captured.Hash is not null, temporaryIdentity!.Value);
            else if (captured.Hash is null) File.Move(temporary, path, overwrite: false);
            else File.Replace(temporary, path, destinationBackupFileName: null);
            owned = false;
            // Publication is terminal: no late cancellation/readback can turn it
            // into a reported unapplied write. Bytes were owned/validated earlier.
            return new(value, path, hash);
        }
        catch (Exception error) when (error is IOException or UnauthorizedAccessException)
        {
            var failed = new DomainException("Configuration.WriteFailed", "Configuration could not be written safely", "inspect the exact configuration path and retry", "WriteError", path, details: error.Message);
            failure = failed; throw failed;
        }
        catch (Exception error) { failure = error; throw; }
        finally
        {
            try
            {
                if (owned)
                {
                    try
                    {
                        if (parent is null) File.Delete(temporary!);
                        else PosixFileSystem.DeleteFile(parent, Path.GetFileName(temporary!), temporary!);
                    }
                    catch (Exception error) when (error is IOException or UnauthorizedAccessException or DomainException)
                    {
                        if (failure is not null) failure.Data["Configuration.CleanupFailure"] = temporary + ": " + error.Message;
                        else throw new DomainException("Configuration.CleanupFailed", "Configuration temporary could not be removed", "inspect the exact temporary path before retrying", "WriteError", temporary, details: error.Message);
                    }
                }
            }
            finally { parent?.Dispose(); identity?.Dispose(); }
        }
    }

    private static (PsdTable Data, string? Hash) Capture(string path)
    {
        WindowsProjectIdentity.GuardAncestors(path);
        if (!File.Exists(path)) return (new(ImmutableDictionary<string, PsdValue>.Empty.WithComparers(StringComparer.CurrentCultureIgnoreCase)), null);
        try
        {
            using var file = TransactionFiles.OpenRead(path);
            if (file.Length > MaximumBytes) throw new FormatException("Data file exceeds the 8 MiB limit.");
            var bytes = new byte[checked((int)file.Length)]; file.ReadExactly(bytes);
            using var stream = new MemoryStream(bytes, writable: false);
            using var reader = new StreamReader(stream, new UTF8Encoding(false, true), detectEncodingFromByteOrderMarks: true);
            return (PsdReader.Parse(reader.ReadToEnd()), Convert.ToHexString(SHA256.HashData(bytes)));
        }
        catch (Exception error) when (error is FormatException or DecoderFallbackException)
        { throw new DomainException("Configuration.InvalidFile", $"Configuration file '{path}' is not a valid PSD1 file", $"repair or remove '{path}', then run modpack config set root <directory>", "InvalidData", path, details: error.Message); }
    }

    private static async Task<NamedProjectLease> Acquire(string directory, string path)
    {
        var key = OperatingSystem.IsLinux() ? directory : directory.ToUpperInvariant();
        try { return await NamedProjectLease.AcquireAsync("configuration-" + TextHash.Compute(key)).ConfigureAwait(false); }
        catch (DomainException error) when (error.Id == "ModpackTools.Transaction.Busy")
        { throw new DomainException("Configuration.Busy", "Another operation owns this configuration write", "retry after the other configuration write finishes", "ResourceBusy", path); }
    }
}
