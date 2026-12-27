using ModpackTools.Core.Transactions;

namespace ModpackTools.Core.Inventory;

internal sealed class ManagedArtifactPaths(IEnumerable<string> destinations)
{
    private readonly ILookup<string, string> paths = destinations.Distinct(StringComparer.InvariantCulture)
        .ToLookup(path => path, StringComparer.InvariantCultureIgnoreCase);

    internal bool Contains(string path)
    {
        if (!paths.Contains(path)) return false;
        var candidates = paths[path];
        // Preserve the established text equivalence for paths of the same
        // casing. A case-only match depends on the filesystem's lookup.
        if (candidates.Any(candidate => StringComparer.InvariantCulture.Equals(candidate, path))) return true;

        var identity = WindowsProjectIdentity.TryReadRegularFileIdentity(path);
        return identity is not null && candidates.Any(candidate => WindowsProjectIdentity.TryReadRegularFileIdentity(candidate) == identity);
    }
}
