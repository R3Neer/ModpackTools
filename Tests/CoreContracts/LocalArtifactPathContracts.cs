using System.IO.Compression;
using ModpackTools.Core.Inventory;
using ModpackTools.Core.Projects;

internal static class LocalArtifactPathContracts
{
    internal static void Verify()
    {
        var root = Path.Combine(Path.GetTempPath(), "mpt-local-artifact-paths-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(Path.Combine(root, ".modpack"));
        try
        {
            File.WriteAllText(Path.Combine(root, ".modpack", "project.psd1"), "@{SchemaVersion=1;Id='physical-content'}");
            File.WriteAllText(Path.Combine(root, "pack.toml"), "name=\"Physical content\"\n");
            var project = ProjectReader.Read(root);
            VerifyCategory(ContentKind.Mod, "mods", "jar");
            VerifyCategory(ContentKind.ResourcePack, "resourcepacks", "zip");
            VerifyCategory(ContentKind.ShaderPack, "shaderpacks", "zip");

            void VerifyCategory(ContentKind kind, string folder, string extension)
            {
                var directory = Path.Combine(root, folder);
                Directory.CreateDirectory(directory);
                var metadata = kind == ContentKind.Mod ? directory : Path.Combine(directory, "metadata");
                Directory.CreateDirectory(metadata);
                var declaredName = "managed." + extension;
                var actualName = "Managed." + extension;
                var declaredPath = Path.Combine(directory, declaredName);
                MakeArchive(Path.Combine(directory, actualName), kind);
                Declare("case", declaredName);
                Declare("exact", "exact." + extension);
                MakeArchive(Path.Combine(directory, "exact." + extension), kind);
                Declare("unicode", "café." + extension);
                MakeArchive(Path.Combine(directory, "cafe\u0301." + extension), kind);

                var caseInsensitive = File.Exists(declaredPath);
                AssertLocalFile(expected: !caseInsensitive);
                if (!caseInsensitive)
                {
                    MakeArchive(declaredPath, kind);
                    AssertLocalFile(expected: true);
                }

                void Declare(string key, string filename) =>
                    File.WriteAllText(Path.Combine(metadata, key + ".pw.toml"), $"name=\"{key}\"\nfilename=\"{filename}\"\n");

                void AssertLocalFile(bool expected)
                {
                    var inventory = InventoryReader.Read(project);
                    var items = kind switch { ContentKind.Mod => inventory.Mods, ContentKind.ResourcePack => inventory.Resources, _ => inventory.Shaders };
                    var locals = items.Where(item => item.Source == ContentSource.Local).ToArray();
                    if (expected ? locals is not [{ Filename: var found, Id: var id }] || found != actualName || id != $"local:{folder}/{declaredName}"
                        : locals.Length != 0)
                    {
                        throw new InvalidOperationException($"Local {kind} filenames do not reflect the filesystem's case matching.");
                    }
                    if (items.Count(item => item.Source == ContentSource.Packwiz) != 3)
                        throw new InvalidOperationException($"Managed {kind} declarations or legacy aliases changed.");
                }
            }
        }
        finally { Directory.Delete(root, recursive: true); }
    }

    private static void MakeArchive(string path, ContentKind kind)
    {
        using var output = new FileStream(path, FileMode.CreateNew);
        using var archive = new ZipArchive(output, ZipArchiveMode.Create);
        if (kind != ContentKind.Mod) return;

        using var entry = archive.CreateEntry("fabric.mod.json").Open();
        entry.Write("""{"name":"Local fixture","environment":"*"}"""u8);
    }
}
