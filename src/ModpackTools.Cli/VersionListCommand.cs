using System.Text.Json;
using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Providers;
using ModpackTools.Core.Inventory;

namespace ModpackTools.Cli;

internal static class VersionListCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var selectors = call.Parse().Positionals;
        if (selectors.Count != 1)
            throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", "modpack content versions <selector>",
                targetData: selectors.Count == 0 ? null : new TextListTarget([.. selectors]));
        var project = call.SelectProject();
        var view = await CompatibleVersions.ReadForSelectorAsync(project, selectors[0], configurationDirectory, DateTimeOffset.UtcNow,
            cancellation: cancellation).ConfigureAwait(false);
        var kind = view.ItemKind switch
        { ContentKind.Mod => "mod", ContentKind.ResourcePack => "resourcepack", ContentKind.ShaderPack => "shaderpack", _ => throw new InvalidOperationException("Unknown content kind.") };
        var envelope = new VersionListEnvelope(1, true, call.Name, call.Arguments,
            new(PublicProject.From(project), new(view.ItemName, kind, view.Versions.Select(PublicVersion.From).ToArray())));
        using var output = new NativeOutputBuffer("Version list", "use a smaller provider version listing");
        using (var writer = new Utf8JsonWriter(output)) JsonSerializer.Serialize(writer, envelope, WireJsonContext.Default.VersionListEnvelope);
        cancellation.ThrowIfCancellationRequested();
        return output.Finish(envelope.Data);
    }
}
