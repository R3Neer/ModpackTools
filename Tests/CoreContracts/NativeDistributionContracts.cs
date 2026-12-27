using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;
using ModpackTools.Core;
using ModpackTools.Core.Distribution;

internal static class NativeDistributionContracts
{
    internal static void Verify()
    {
        var rid = (OperatingSystem.IsWindows(), OperatingSystem.IsLinux(), OperatingSystem.IsMacOS(),
            RuntimeInformation.ProcessArchitecture) switch
        {
            (true, _, _, Architecture.X64) => "win-x64",
            (_, true, _, Architecture.X64) => "linux-x64",
            (_, _, true, Architecture.Arm64) => "osx-arm64",
            _ => throw new PlatformNotSupportedException()
        };
        Assert(HostPlatform.Rid == rid, "runtime identifier");
        string suffix = OperatingSystem.IsWindows() ? ".exe" : "";
        foreach (var role in new[] { "modpack", "modpacktools", "modpacktools-setup" })
        {
            Assert(HostPlatform.Executable(role) == role + suffix, "native role name");
            Assert(NativePackageManifest.PayloadPaths.Contains(role + suffix), "native role is in the manifest");
        }

        string digest = new('A', 64);
        var manifest = NativePackageManifest.Create("5.1.0", NativePackageManifest.PayloadPaths
            .Select(name => new NativePackageFile(name, 1, digest)));
        Assert(manifest.Rid == rid && manifest.CoreProtocol == 1 && manifest.BootstrapProtocol == 1
            && manifest.Files.Length == 17, "protocol-1 manifest shape is preserved");
        string foreign = rid == "win-x64" ? "linux-x64" : "win-x64";
        Reject(() => (manifest with { Rid = foreign }).Validate(), "Package.InvalidManifest");

        string valid = Asset(rid, digest);
        string other = Asset(foreign, new('B', 64));
        var selected = NativeReleaseChannel.Parse(Release(other + "," + valid));
        Assert(selected.Asset?.Name == $"ModpackTools-Native-{rid}-5.1.0.zip" && selected.Asset.Sha256 == digest,
            "only the current platform release asset is selected");
        Assert(NativeReleaseChannel.Parse(Release(other)).Asset is null, "foreign native assets cannot be installed");
        Reject(() => NativeReleaseChannel.Parse(Release(valid + "," + valid)), "SelfUpdate.InvalidAsset");

        var temporary = Directory.CreateTempSubdirectory("modpacktools-distribution-");
        try
        {
            var root = Path.Combine(temporary.FullName, "application");
            var owned = NativeInstallationRoot.Create(root);
            Assert(owned.NuExecutable == "" && owned.SchemaVersion == 1 && owned.BootstrapProtocol == 1
                && NativeInstallationRoot.Read(root) == owned, "optional Nu retains protocol-1 ownership");
            Reject(() => NativeInstallationRoot.Create(root), "Installation.RootOccupied");
            Assert(NativeInstallationRoot.Read(root) == owned, "occupied-root rejection preserves the owner");
            VerifyArchiveRead(temporary.FullName);
        }
        finally
        {
            temporary.Delete(recursive: true);
        }
    }

    private static void VerifyArchiveRead(string directory)
    {
        // Use incompressible data to force a backward seek to the 65,557-byte
        // ZIP tail after hashing to EOF, followed by the central and local reads.
        var payload = new byte[128 * 1024];
        new Random(2116).NextBytes(payload);
        var executable = File.ReadAllBytes(Environment.ProcessPath!);
        var names = new HashSet<string>([HostPlatform.Executable("modpack"), HostPlatform.Executable("modpacktools"),
            HostPlatform.Executable("modpacktools-setup")], StringComparer.Ordinal);
        var files = NativePackageManifest.PayloadPaths.ToDictionary(name => name,
            name => names.Contains(name) ? executable : name == "README.md" ? payload : "fixture"u8.ToArray());
        var manifest = NativePackageManifest.Create("5.1.0", files.Select(entry =>
            new NativePackageFile(entry.Key, entry.Value.Length, Convert.ToHexString(SHA256.HashData(entry.Value)))));

        var archivePath = Path.Combine(directory, "seek-test.zip");
        using (var stream = File.Create(archivePath))
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create))
        {
            foreach (var (name, bytes) in files)
            {
                using var output = archive.CreateEntry(name, CompressionLevel.Fastest).Open();
                output.Write(bytes);
            }
            using var manifestOutput = archive.CreateEntry("package.json", CompressionLevel.Fastest).Open();
            manifestOutput.Write(manifest.ToBytes());
        }

        string digest;
        using (var input = File.OpenRead(archivePath))
        {
            Assert(input.Length > 65557, "archive spans more than the maximum footer search");
            digest = Convert.ToHexString(SHA256.HashData(input));
        }
        var prepared = NativePackageArchive.Prepare(archivePath, digest, directory);
        Assert(prepared.ArchiveSha256 == digest && prepared.Manifest.BuildId == manifest.BuildId,
            "reads after seeking still describe the authenticated archive");
    }

    internal static async Task<int> RunWaitingChildAsync()
    {
        var ready = Environment.GetEnvironmentVariable("MODPACKTOOLS_TEST_READY_PATH");
        var release = Environment.GetEnvironmentVariable("MODPACKTOOLS_TEST_RELEASE_PATH");
        ArgumentException.ThrowIfNullOrWhiteSpace(ready);
        ArgumentException.ThrowIfNullOrWhiteSpace(release);
        File.WriteAllText(ready, "ready");
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(30));
        while (!File.Exists(release))
            await Task.Delay(20, deadline.Token).ConfigureAwait(false);
        Console.WriteLine("done");
        return 0;
    }

    private static string Asset(string rid, string digest)
    {
        string name = $"ModpackTools-Native-{rid}-5.1.0.zip";
        return $$"""
            {"name":"{{name}}","browser_download_url":"https://github.com/R3Neer/ModpackTools/releases/download/v5.1.0/{{name}}","digest":"sha256:{{digest}}","size":512,"state":"uploaded"}
            """;
    }

    private static byte[] Release(string assets) => Encoding.UTF8.GetBytes($$"""
        {"tag_name":"v5.1.0","draft":false,"prerelease":false,"html_url":"https://github.com/R3Neer/ModpackTools/releases/tag/v5.1.0","assets":[{{assets}}]}
        """);

    private static void Reject(Action action, string id)
    {
        try { action(); }
        catch (DomainException error) when (error.Id == "ModpackTools." + id) { return; }
        throw new InvalidOperationException("Expected native distribution failure: " + id);
    }

    private static void Assert(bool condition, string message)
    {
        if (!condition) throw new InvalidOperationException("Native distribution contract: " + message);
    }
}
