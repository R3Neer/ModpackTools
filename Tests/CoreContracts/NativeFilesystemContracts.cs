using System.Diagnostics;
using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Source;
using ModpackTools.Core.Transactions;

internal static class NativeFilesystemContracts
{
    internal static void Verify()
    {
        var path = Path.Combine(Path.GetTempPath(), "ModpackTools hélice " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(path);
        try
        {
            var identity = FileTreeTransaction.InspectIdentity(path);
            Assert(identity.FileIdentity.Length == 48 && identity.FileIdentity.All(char.IsAsciiHexDigit),
                "journal-width physical identity");
            Assert(identity == FileTreeTransaction.InspectIdentity(identity.CanonicalRoot), "canonical directory identity");
            var child = Path.Combine(path, "child");
            Directory.CreateDirectory(child);
            Assert(FileTreeTransaction.InspectIdentity(child).FileIdentity != identity.FileIdentity, "different directory identity");

            File.WriteAllText(Path.Combine(child, "données.txt"), "readable\n");
            var source = SourceTree.Read(path);
            Assert(source.Files.ContainsKey("child/données.txt"), "portable relative path for a native name");

            if (OperatingSystem.IsWindows()) return;

            var alias = Path.Combine(path, "alias");
            Directory.CreateSymbolicLink(alias, child);
            Reject(() => FileTreeTransaction.InspectIdentity(alias), "Transaction.LinkedPath");
            Directory.Delete(alias);

            var fifo = Path.Combine(path, "config.psd1");
            var start = new ProcessStartInfo("/usr/bin/mkfifo") { UseShellExecute = false, ArgumentList = { fifo } };
            using (var fixture = Process.Start(start) ?? throw new Exception("Could not start the FIFO fixture"))
            {
                fixture.WaitForExit();
                Assert(fixture.ExitCode == 0, "FIFO fixture was created");
            }
            Reject(() => SourceTree.Read(path), "Transaction.UnsupportedTopology");
            Reject(() => ConfigurationReader.ReadRoot(path), "Transaction.UnsupportedTopology");
            File.Delete(fifo);

            File.WriteAllText(Path.Combine(path, @"literal\separator"), "");
            Reject(() => SourceTree.Read(path), "Transaction.UnsafePath");
        }
        finally { Directory.Delete(path, recursive: true); }
    }

    private static void Reject(Action action, string id)
    {
        try { action(); }
        catch (DomainException error) when (error.Id == "ModpackTools." + id) { return; }
        throw new Exception("Expected native filesystem failure: " + id);
    }

    private static void Assert(bool condition, string description)
    {
        if (!condition) throw new Exception("Native filesystem contract: " + description);
    }
}
