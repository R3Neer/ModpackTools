using ModpackTools.Core.Transactions;

namespace ModpackTools.Core.Providers;

internal static class ProviderCachePath
{
    internal static FileStream OpenRead(string path)
    {
        if (OperatingSystem.IsWindows())
            return new(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete);

        try { return TransactionFiles.OpenRead(path); }
        catch (DomainException error) when (error.Id == "ModpackTools.Transaction.UnsupportedTopology" && Directory.Exists(path))
        {
            throw new UnauthorizedAccessException(error.Message, error);
        }
        catch (DomainException error)
        {
            throw new IOException(error.Message, error);
        }
    }

    internal static void Guard(string path, string linkedId, string linkedMessage)
    {
        try { WindowsProjectIdentity.GuardAncestors(path); }
        catch (DomainException error) when (error.Id == "ModpackTools.Transaction.LinkedPath")
        {
            throw new DomainException(linkedId, linkedMessage, "use a regular private cache directory",
                "InvalidData", targetData: error.Target);
        }
    }
}
