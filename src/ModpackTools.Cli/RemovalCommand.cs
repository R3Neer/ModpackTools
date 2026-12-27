using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Inventory;
using ModpackTools.Core.Processes;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Resolution;

namespace ModpackTools.Cli;

internal static class RemovalCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var (values, options) = call.Parse();
        if (values.Count == 0) throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", "modpack content remove <selector...> [options]");
        var project = call.SelectProject();
        var type = options.GetValueOrDefault("type") ?? "all"; var normalized = InventorySelector.NormalizeType(type);
        var now = DateTimeOffset.UtcNow; var kinds = normalized switch
        { InventoryType.Mod => new[] { "mod" }, InventoryType.ResourcePack => ["resourcepack"], InventoryType.ShaderPack => ["shaderpack"], _ => ["mod", "resourcepack", "shaderpack"] };
        var selectors = BatchSelectorResolver.ResolveFromDirectory([.. values], configurationDirectory, project.Id, now, new(kinds));
        selectors = RemovalSelector.Resolve(InventoryReader.Read(project), selectors, type);
        var planning = new RemovalPlanRequest(selectors, type, options.ContainsKey("cascade"), options.ContainsKey("autoremove"), options.ContainsKey("strict"));
        var state = ToolPaths.StateHome;
        var dryRun = options.ContainsKey("dry-run");
        using var previewOutput = new TransactionResponse(call.Name, call.Arguments, dryRun, project.Root, isPreview: !dryRun);
        var preview = await RemovalOperation.ExecuteAsync(project, new(planning, true), configurationDirectory, state, now, ResolveTool, Environment.ProcessPath!,
            cancellation: cancellation, prepareOutput: call.IncludePresentation ? previewOutput.PrepareRemovalAsync : previewOutput.PrepareAsync<RemovalPlan>).ConfigureAwait(false);
        if (call.Request.ReviewToken is not null)
            RemovalPresentation.From(new(preview.Result, preview.Changes, preview.Expectation)).AssertReviewed(call.Request.ReviewToken);
        // Machine mode never reads terminal input. Explicit --yes authorizes the
        // reviewed, source-bound application; otherwise return its safe preview.
        if (dryRun || preview.Changes.IsEmpty || !options.ContainsKey("yes")) return previewOutput.Finish(preview);
        using var output = new TransactionResponse(call.Name, call.Arguments, false, project.Root);
        var result = await RemovalOperation.ExecuteAsync(project, new(planning), configurationDirectory, state, now, ResolveTool, Environment.ProcessPath!,
            expected: preview.Expectation, cancellation: cancellation, prepareOutput: call.IncludePresentation ? output.PrepareRemovalAsync : output.PrepareAsync<RemovalPlan>).ConfigureAwait(false);
        return output.Finish(result);
        PackwizObservation ResolveTool() => PackwizRefresh.ResolveForConfiguration(configurationDirectory);
    }
}
