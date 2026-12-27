using ModpackTools.Core.Transactions;

namespace ModpackTools.Core.Artifacts;

internal static class ArchiveInput
{
    internal static Stream Open(string path)
    {
        if (OperatingSystem.IsWindows()) return File.OpenRead(path);

        try { return TransactionFiles.OpenSeekableRead(path, long.MaxValue); }
        catch (DomainException error)
        {
            // Archive callers already distinguish unreadable files from valid
            // archives with missing declarations.
            throw new IOException(error.Message, error);
        }
    }
}
