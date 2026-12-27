using System.Globalization;
using System.Text;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Transactions;

namespace ModpackTools.Core.Build;

internal sealed class PackwizExportRules(string ignorePath, string? backup)
{
    internal static async Task<PackwizExportRules> ApplyAsync(ProjectContext stage, CancellationToken cancellation)
    {
        // Packwiz reads the ignore file next to the index. Keep the original in
        // the transaction workspace, outside the tree that Packwiz can export.
        var indexRoot = Path.GetDirectoryName(stage.IndexPath)!;
        var path = TransactionFiles.Within(indexRoot, ".packwizignore");
        var backup = File.Exists(path) ? Path.Combine(Path.GetDirectoryName(stage.Root)!, "packwizignore-" + Guid.NewGuid().ToString("N")) : null;
        if (backup is not null) File.Move(path, backup);
        await using var staged = new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None);
        if (backup is not null)
        {
            using var original = TransactionFiles.OpenRead(backup);
            await original.CopyToAsync(staged, cancellation).ConfigureAwait(false);
        }

        // Packwiz walks paths relative to its working directory. Escape a
        // nested index prefix for the gitignore library's Go regex engine.
        var relative = Relative(stage.Root, indexRoot);
        var prefix = new StringBuilder("/");
        if (relative != ".")
        {
            foreach (var rune in relative.EnumerateRunes())
            {
                if (rune.Value == '/') prefix.Append('/');
                else prefix.Append(@"\x{").Append(rune.Value.ToString("X", CultureInfo.InvariantCulture)).Append('}');
            }
            prefix.Append('/');
        }
        var rules = $"\n{prefix}.[mM][oO][dD][pP][aA][cC][kK]/**\n{prefix}[dD][iI][sS][tT]/**\n";
        await staged.WriteAsync(Encoding.UTF8.GetBytes(rules), cancellation).ConfigureAwait(false);
        return new(path, backup);
    }

    // Only restore after Packwiz has exited successfully. Failures are handled
    // by the transaction, which may retain the entire workspace.
    internal void Restore()
    {
        WindowsProjectIdentity.GuardAncestors(ignorePath);
        if (backup is null) File.Delete(ignorePath);
        else File.Move(backup, ignorePath, overwrite: true);
    }

    internal static void AssertIndex(ProjectContext stage, ProjectIndexReport index, bool noRefresh, CancellationToken cancellation)
    {
        foreach (var file in index.Files)
        {
            cancellation.ThrowIfCancellationRequested();
            var relative = Relative(stage.Root, file.Path);
            if (!Reserved(relative) && !Reserved(file.RelativePath.Replace('\\', '/'))) continue;
            throw new DomainException("Build.UnsafeIndex", "The Packwiz index includes a reserved export path",
                noRefresh ? "omit --no-refresh to rebuild the index" : "inspect the Packwiz refresh result",
                noRefresh ? "InvalidData" : "InvalidResult", relative);
        }
    }

    internal static void AssertArchiveEntry(string path)
    {
        var separator = path.IndexOf('/');
        var first = separator < 0 ? path.AsSpan() : path.AsSpan(0, separator);
        if (separator >= 0 && (first.Equals("overrides", StringComparison.OrdinalIgnoreCase)
            || first.Equals("client-overrides", StringComparison.OrdinalIgnoreCase)
            || first.Equals("server-overrides", StringComparison.OrdinalIgnoreCase)))
        {
            AssertArchiveFile(path[(separator + 1)..], path);
        }
        else
        {
            AssertArchiveFile(path, path);
        }
    }

    internal static void AssertArchiveFile(string relative, string? entry = null)
    {
        if (Reserved(relative))
            throw new DomainException("Build.ArtifactMismatch", "The generated artifact includes a reserved export path",
                "inspect the Packwiz export and retry", "InvalidResult", entry ?? relative);
    }

    private static bool Reserved(string relative)
    {
        var separator = relative.IndexOf('/');
        var first = separator < 0 ? relative.AsSpan() : relative.AsSpan(0, separator);
        return first.Equals(".modpack", StringComparison.OrdinalIgnoreCase) || first.Equals("dist", StringComparison.OrdinalIgnoreCase);
    }

    private static string Relative(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');
}
