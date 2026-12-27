using System.Collections.Immutable;

namespace ModpackTools.Core.Dependencies;

// Trust comes from the caller's pinned release metadata, never from the archive.
public sealed record DependencyPackage(string Version, string ArchiveSha256, string ExecutableSha256,
    string Executable = "packwiz.exe", string License = "LICENSE.packwiz.txt")
{
    private const string Revision = "dfd8b68";
    public static DependencyPackage Packwiz { get; } = HostPlatform.Rid switch
    {
        "win-x64" => new(Revision,
            "899CA7D4DF273BD4F2B916FB7361E5B32B55F092393C2C90FA47B14C38509F31",
            "7182F0B513A4FF117CA252B7EAEA2CEDEEDE19DD9A0BED77A10403D75A3C9295"),
        "linux-x64" => new(Revision,
            "4424836DDCF8DFB1011F27C6D21C1855C60D7B93E23E3304C0A84BAEBFE33875",
            "88B0D57703EDF8B30BE2199641E2F9372D87C0D654CEFE46E37FF9189BA1B203", "packwiz"),
        "osx-arm64" => new(Revision,
            "B05B572AB44368C987E1973C1F80CDAFF23687D59FA40E2ACD3599497C742CDD",
            "DCED1BD80B8DB7ECA55312F80AEB039922FAC4FF0B5EF86F25459A0D4F80CFEA", "packwiz"),
        _ => throw new PlatformNotSupportedException()
    };

    public static Uri PackwizUri { get; } = OperatingSystem.IsWindows()
        ? new("https://github.com/R3Neer/ModpackTools/releases/download/v1.0.0/ModpackTools-Packwiz-win-x64-dfd8b68.zip")
        : new("embedded:ModpackTools.Packwiz.zip");
}
public sealed record DependencyArchiveLimits(long MaximumArchiveBytes = 256 * 1024 * 1024,
    long MaximumExpandedBytes = 512 * 1024 * 1024, long MaximumLicenseBytes = 1024 * 1024, int MaximumEntries = 256);
public sealed record PreparedDependencyFile(string Name, string Sha256, long Length);
public sealed record PreparedDependency(string Directory, string Version, ImmutableArray<PreparedDependencyFile> Files);
