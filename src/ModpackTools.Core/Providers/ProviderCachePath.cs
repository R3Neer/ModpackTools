using ModpackTools.Core.Transactions;

namespace ModpackTools.Core.Providers;

internal static class ProviderCachePath
{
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
