using System.IO.Compression;
using System.Text;
using ModpackTools.Core;
using ModpackTools.Core.Build;
using ModpackTools.Core.Processes;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Source;

internal static class BuildContracts
{
    public static async Task VerifyAsync(string packwiz)
    {
        if (!File.Exists(packwiz)) throw new ArgumentException("Supply an existing native Packwiz executable.");
        var home = Path.Combine(Path.GetTempPath(), "mpt-build-" + Guid.NewGuid().ToString("N")); var root = Path.Combine(home, "pack with spaces");
        Directory.CreateDirectory(Path.Combine(root, ".modpack")); Directory.CreateDirectory(Path.Combine(root, "mods"));
        Directory.CreateDirectory(Path.Combine(root, "resourcepacks")); Directory.CreateDirectory(Path.Combine(root, "config"));
        try
        {
            File.WriteAllText(Path.Combine(root, ".modpack", "project.psd1"), "@{SchemaVersion=1;Id='build-fixture';OutputName='fixture.mrpack'}");
            File.WriteAllText(Path.Combine(root, ".modpack", "metadata.psd1"), "@{Mods=@{};Unknown=@{Empty=@()}}");
            File.WriteAllText(Path.Combine(root, "pack.toml"), "name=\"Build\"\nversion=\"1\"\n[index]\nfile=\"index.toml\"\n[versions]\nminecraft=\"1.21\"\nfabric=\"0.16\"\n");
            File.WriteAllText(Path.Combine(root, "index.toml"), "hash-format=\"sha256\"\nfiles=[]\n");
            File.WriteAllText(Path.Combine(root, "config", "fixture.txt"), "preserve these bytes\n");
            Directory.CreateDirectory(Path.Combine(root, "config", "dist"));
            File.WriteAllText(Path.Combine(root, "config", "dist", "included.txt"), "legitimate nested content");
            Zip("mods/local.jar", "fabric.mod.json", "{\"schemaVersion\":1,\"id\":\"local_fixture\",\"version\":\"1.0.0\",\"environment\":\"*\"}");
            Zip("resourcepacks/local.zip", "pack.mcmeta", "{\"pack\":{\"pack_format\":34,\"description\":\"Local\"}}");
            var project = ProjectReader.Read(root); var before = Fingerprint();
            var preview = await Execute(true);
            Assert(!preview.Applied && preview.Result.Size > 0 && preview.Result.Snapshot.Any(item => item.Path == "mods/local.jar") && Fingerprint() == before,
                "complete preview validates local content without modifying sources");
            try { _ = await Execute(false, fail: true); throw new Exception("Output failure accepted."); }
            catch (DomainException error) when (error.Id == "ModpackTools.Transaction.IoFailed" && error.Details == "fixture output preparation fails") { }
            Assert(Fingerprint() == before, "precommit output failure preserves every source byte");
            var applied = await Execute(false);
            Assert(applied.Applied && File.Exists(applied.Result.Path) && ProjectIndex.Read(project).Valid, "complete build and fresh index are committed together");
            Assert(MrpackSnapshot.Compare(applied.Result.Snapshot, MrpackSnapshot.Read(applied.Result.Path)).Total == 0, "published archive equals validated snapshot");
            AssertClean(applied.Result.Path, "overrides/config/dist/included.txt");
            var ignore = Path.Combine(root, ".packwizignore");
            Assert(!File.Exists(ignore), "build did not create an ignore file in the project");

            var ignoreBytes = Encoding.UTF8.GetBytes("# reglas de usuario\r\n!*.mrpack\r\n!.modpack/**\r\n!dist/**");
            File.WriteAllBytes(ignore, ignoreBytes);
            var report = Path.Combine(root, "dist", "generated-report.txt");
            File.WriteAllText(report, "local build report");
            var previousBytes = File.ReadAllBytes(applied.Result.Path);
            var kept = await Execute(false, keep: true, noRefresh: true);
            Assert(kept.Applied && kept.Result.Path != applied.Result.Path && File.Exists(kept.Result.Path)
                && File.ReadAllBytes(applied.Result.Path).SequenceEqual(previousBytes), "keep-old preserves previous archive bytes");
            AssertClean(kept.Result.Path, "overrides/config/dist/included.txt");
            Assert(File.ReadAllBytes(ignore).SequenceEqual(ignoreBytes) && File.ReadAllText(report) == "local build report",
                "build preserves the original ignore file, generated reports and previous exports");

            var cleaned = await ProjectDiff.CompareAsync(project, Configuration(), State(), Tool, Environment.ProcessPath!);
            Assert(cleaned.Result.Comparison.Total == 0, "diff compares exports using the same exclusions");
            var current = await ArtifactFreshness.ReadAsync(project, Configuration(), State(), Tool, Environment.ProcessPath!);
            Assert(current.State == "current", "freshness recognizes the clean archive: " + current.Error);

            await NativeTool.RunAsync(packwiz, ["refresh"], root, Environment.ProcessPath!);
            var unsafeIndex = ProjectIndex.Read(project);
            Assert(unsafeIndex.Valid && unsafeIndex.Files.Any(file => file.RelativePath == ".modpack/metadata.psd1")
                && unsafeIndex.Files.Any(file => file.RelativePath == "dist/fixture.mrpack"), "older unfiltered refresh reproduces both reserved paths");
            before = Fingerprint();
            try
            {
                _ = await BuildOperation.ExecuteAsync(project, new(NoRefresh: true), Configuration(), State(), DateTimeOffset.UtcNow,
                    () => throw new InvalidOperationException("The unsafe frozen index started Packwiz."), Environment.ProcessPath!);
                throw new InvalidOperationException("The unsafe frozen index was accepted.");
            }
            catch (DomainException error) when (error.Id == "ModpackTools.Build.UnsafeIndex"
                && error.Hint.Contains("omit --no-refresh", StringComparison.Ordinal)) { }
            Assert(Fingerprint() == before, "unsafe no-refresh did not publish or change the project");
            var repaired = await Execute(false);
            AssertClean(repaired.Result.Path, "overrides/config/dist/included.txt");
            Assert(!ProjectIndex.Read(project).Files.Any(file => file.RelativePath.StartsWith(".modpack/", StringComparison.Ordinal)
                || file.RelativePath.StartsWith("dist/", StringComparison.Ordinal)), "refresh repairs a previously contaminated index");

            before = Fingerprint();
            await VerifyRejectedExports(repaired.Result.Path);
            Assert(Fingerprint() == before, "validation rejects contaminated exporter results before publication");

            var legacy = Path.Combine(root, "dist", "historical.mrpack");
            File.Copy(repaired.Result.Path, legacy);
            using (var zip = ZipFile.Open(legacy, ZipArchiveMode.Update))
            {
                using (var entry = zip.CreateEntry("overrides/.modpack/legacy.psd1").Open()) entry.Write("old private data"u8);
                using (var entry = zip.CreateEntry("overrides/dist/generated-report.txt").Open()) entry.Write("old generated report"u8);
            }
            File.SetLastWriteTimeUtc(legacy, DateTime.UtcNow.AddMinutes(2));
            before = Fingerprint();
            var legacyDiff = await ProjectDiff.CompareAsync(project, Configuration(), State(), Tool, Environment.ProcessPath!);
            Assert(legacyDiff.Result.BaselinePath == legacy && legacyDiff.Result.Comparison.Removed.Length == 2
                && legacyDiff.Result.Comparison.Total == 2, "diff reports the two unsafe entries removed from a historical archive");
            var stale = await ArtifactFreshness.ReadAsync(project, Configuration(), State(), Tool, Environment.ProcessPath!);
            Assert(stale.State == "stale" && stale.Comparison.Removed.Length == 2 && Fingerprint() == before,
                "freshness detects historical private content and leaves the original tree intact");

            Task<ModpackTools.Core.Transactions.TransactionResult<BuildResult>> Execute(bool dry, bool fail = false, bool keep = false, bool noRefresh = false) =>
                BuildOperation.ExecuteAsync(project, new(NoRefresh: noRefresh, KeepOld: keep, DryRun: dry), Configuration(), State(),
                    new DateTimeOffset(2026, 10, 15, 12, 0, 0, TimeSpan.Zero), Tool, Environment.ProcessPath!,
                    prepareOutput: fail ? (_, _) => throw new IOException("fixture output preparation fails") : null);
            async Task VerifyRejectedExports(string source)
            {
                const string fixture = "MODPACKTOOLS_TEST_EXPORT_ARCHIVE_PATH";
                var previous = Environment.GetEnvironmentVariable(fixture);
                var substituted = Path.Combine(home, "substitute.mrpack");
                try
                {
                    Environment.SetEnvironmentVariable(fixture, substituted);
                    foreach (var forbidden in new[] { "overrides/.modpack/private.txt", "client-overrides/DiSt/", "dist/manifest.jar" })
                    {
                        File.Copy(source, substituted, overwrite: true);
                        using (var zip = ZipFile.Open(substituted, ZipArchiveMode.Update))
                        {
                            if (forbidden == "dist/manifest.jar")
                            {
                                zip.GetEntry("modrinth.index.json")!.Delete();
                                using var writer = new StreamWriter(zip.CreateEntry("modrinth.index.json").Open());
                                writer.Write("""
                                    {"formatVersion":1,"game":"minecraft","name":"Build","versionId":"1",
                                    "dependencies":{},"files":[{"path":"dist/manifest.jar","hashes":{},"downloads":[],"fileSize":0}]}
                                    """);
                            }
                            else
                            {
                                using var entry = zip.CreateEntry(forbidden).Open();
                                if (!forbidden.EndsWith('/')) entry.Write("private data"u8);
                            }
                        }
                        try
                        {
                            _ = await BuildOperation.ExecuteAsync(project, new(NoRefresh: true), Configuration(), State(), DateTimeOffset.UtcNow,
                                () => new(true, Environment.ProcessPath!, "fixture", null), Environment.ProcessPath!);
                            throw new InvalidOperationException("Reserved exporter output was accepted: " + forbidden);
                        }
                        catch (DomainException error) when (error.Id == "ModpackTools.Build.ArtifactMismatch"
                            && error.Target is TextTarget { Value: var path } && path == forbidden) { }
                    }
                }
                finally { Environment.SetEnvironmentVariable(fixture, previous); }
            }

            string Configuration() => Path.Combine(home, "configuration");
            string State() => Path.Combine(home, "state");
            PackwizObservation Tool() => new(true, packwiz, "fixture", null);
            string Fingerprint() => SourceFingerprint.All(SourceTree.Read(root));
            void Zip(string path, string entry, string content)
            {
                using var file = File.Create(Path.Combine(root, path)); using var archive = new ZipArchive(file, ZipArchiveMode.Create);
                using var writer = new StreamWriter(archive.CreateEntry(entry).Open(), new UTF8Encoding(false)); writer.Write(content);
            }
        }
        finally { Directory.Delete(home, true); }
    }
    private static void AssertClean(string path, string included)
    {
        using var archive = ZipFile.OpenRead(path);
        Assert(archive.GetEntry(included) is not null, "unrelated nested content is still exported");
        Assert(!archive.Entries.Any(entry => entry.FullName.StartsWith("overrides/.modpack/", StringComparison.OrdinalIgnoreCase)
            || entry.FullName.StartsWith("overrides/dist/", StringComparison.OrdinalIgnoreCase)),
            "artifact omits private metadata and prior build output");
    }

    private static void Assert(bool condition, string message) { if (!condition) throw new Exception("Build operation contract: " + message); }
}
