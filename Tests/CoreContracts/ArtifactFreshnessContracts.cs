using ModpackTools.Core.Build;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Source;

internal static class ArtifactFreshnessContracts
{
    public static async Task VerifyAsync(string packwiz)
    {
        if (!File.Exists(packwiz)) throw new ArgumentException("Supply an existing native Packwiz executable.");
        var home = Path.Combine(Path.GetTempPath(), "mpt-freshness-" + Guid.NewGuid().ToString("N")); var root = Path.Combine(home, "pack with spaces");
        var indexRoot = Path.Combine(root, "pack index[1]");
        Directory.CreateDirectory(Path.Combine(root, ".modpack"));
        Directory.CreateDirectory(Path.Combine(indexRoot, "config"));
        Directory.CreateDirectory(Path.Combine(indexRoot, ".MoDpAcK"));
        Directory.CreateDirectory(Path.Combine(indexRoot, "DiSt"));
        try
        {
            File.WriteAllText(Path.Combine(root, ".modpack", "project.psd1"), "@{SchemaVersion=1;Id='freshness-fixture';OutputName='fixture.mrpack'}");
            File.WriteAllText(Path.Combine(root, ".modpack", "metadata.psd1"), "@{Mods=@{}}");
            var manifest = Path.Combine(root, "pack.toml");
            File.WriteAllText(manifest, "name=\"Freshness\"\nversion=\"1\"\n[index]\nfile=\"pack index[1]/index.toml\"\n[versions]\nminecraft=\"1.21\"\nfabric=\"0.16\"\n");
            File.WriteAllText(Path.Combine(indexRoot, "index.toml"), "hash-format=\"sha256\"\nfiles=[]\n");
            File.WriteAllText(Path.Combine(indexRoot, "config", "fixture.txt"), "same\n");
            File.WriteAllText(Path.Combine(indexRoot, ".MoDpAcK", "private.txt"), "excluded metadata");
            File.WriteAllText(Path.Combine(indexRoot, "DiSt", "output.txt"), "excluded archive");
            var userIgnore = Path.Combine(indexRoot, ".packwizignore");
            File.WriteAllText(userIgnore, "!*.mrpack\n");
            var project = ProjectReader.Read(root); var config = Path.Combine(home, "configuration"); var state = Path.Combine(home, "state");
            var badTool = Path.Combine(home, "not a native executable.exe"); File.WriteAllText(badTool, "not a PE file");
            var built = await BuildOperation.ExecuteAsync(project, new(), config, state, DateTimeOffset.UtcNow, Tool, Environment.ProcessPath!);
            Assert(built.Result.Snapshot.Any(item => item.Path == "config/fixture.txt")
                && !built.Result.Snapshot.Any(item => item.Path.EndsWith("/private.txt", StringComparison.Ordinal)
                    || item.Path.EndsWith("/output.txt", StringComparison.Ordinal))
                && File.ReadAllText(userIgnore) == "!*.mrpack\n", "nested index exports only public content and preserves its ignore file");
            var current = await Read(false);
            Assert(current.State == "current" && !current.FromCache, "uncached complete artifact verified");
            var cached = await Read(true);
            Assert(cached.State == "current" && cached.FromCache, "strong identity hit needs no Packwiz execution");
            var caseSibling = Path.Combine(home, "Pack with spaces");
            if (!OperatingSystem.IsWindows() && !Directory.Exists(caseSibling))
            {
                foreach (var original in Directory.EnumerateFiles(root, "*", SearchOption.AllDirectories))
                {
                    var copy = Path.Combine(caseSibling, Path.GetRelativePath(root, original));
                    Directory.CreateDirectory(Path.GetDirectoryName(copy)!);
                    File.Copy(original, copy);
                }
                var sibling = ProjectReader.Read(caseSibling);
                var observedSibling = await ArtifactFreshness.ReadAsync(sibling, config, state, Tool, Environment.ProcessPath!);
                Assert(observedSibling.State == "current" && !observedSibling.FromCache, "case-distinct sibling gets its own verification");
                var observedOriginal = await Read(true);
                Assert(observedOriginal.State == "current" && observedOriginal.FromCache, "case-distinct cache entries do not replace each other");
            }
            File.WriteAllText(manifest, "description=\"changed description\"\n" + File.ReadAllText(manifest));
            var stale = await Read(false);
            Assert(stale.State == "stale" && !stale.FromCache && stale.Comparison.Changed.Single().Path == "summary", "changed summary cannot be called current");
            var newer = Path.Combine(root, "dist", "new-latest.mrpack"); File.Copy(built.Result.Path, newer); File.SetLastWriteTimeUtc(newer, File.GetLastWriteTimeUtc(built.Result.Path).AddMinutes(1));
            var changedSelection = await Read(true);
            Assert(changedSelection.State == "unknown" && !changedSelection.FromCache, "a newly selected baseline invalidates a strong cache hit");
            ModpackTools.Core.Processes.PackwizObservation Tool() => new(true, packwiz, "fixture", null);
            async Task<ArtifactFreshnessResult> Read(bool failTool)
            {
                var before = SourceFingerprint.All(SourceTree.Read(root));
                var result = await ArtifactFreshness.ReadAsync(project, config, state, failTool ? () => new(true, badTool, "fixture", null) : Tool, Environment.ProcessPath!);
                Assert(SourceFingerprint.All(SourceTree.Read(root)) == before, "freshness leaves every original byte unchanged"); return result;
            }
        }
        finally { Directory.Delete(home, true); }
    }
    private static void Assert(bool condition, string message) { if (!condition) throw new Exception("Artifact freshness contract: " + message); }
}
