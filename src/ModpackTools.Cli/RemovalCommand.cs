using ModpackTools.Core;
using ModpackTools.Core.Inventory;
using ModpackTools.Core.Processes;
using ModpackTools.Core.Resolution;
using ModpackTools.Core.Transactions;

namespace ModpackTools.Cli;

internal static class RemovalCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var (values, options) = call.Parse();
        if (values.Count == 0) throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", "modpack content remove <selector...> [options]");
        var project = call.SelectProject();
        var type = options.GetValueOrDefault("type") ?? "all";
        var now = DateTimeOffset.UtcNow;
        string[] kinds = InventorySelector.NormalizeType(type) switch
        {
            InventoryType.Mod => ["mod"],
            InventoryType.ResourcePack => ["resourcepack"],
            InventoryType.ShaderPack => ["shaderpack"],
            _ => ["mod", "resourcepack", "shaderpack"]
        };
        var selectors = BatchSelectorResolver.ResolveFromDirectory([.. values], configurationDirectory, project.Id, now, new(kinds));
        selectors = RemovalSelector.Resolve(InventoryReader.Read(project), selectors, type);
        var planning = new RemovalPlanRequest(selectors, type, options.ContainsKey("cascade"), options.ContainsKey("autoremove"), options.ContainsKey("strict"));
        var state = ToolPaths.StateHome;
        var dryRun = options.ContainsKey("dry-run");
        var review = call.Request.ReviewToken;
        TransactionExpectation? expected = null;
        if (review is null)
        {
            // An unattended --yes still binds the application to a complete dry run.
            using var response = new TransactionResponse(call.Name, call.Arguments, dryRun, project.Root, isPreview: !dryRun);
            var preview = await RemovalOperation.ExecuteAsync(project, new(planning, true), configurationDirectory,
                state, now, ResolveTool, Environment.ProcessPath!, cancellation: cancellation,
                prepareOutput: call.IncludePresentation ? response.PrepareRemovalAsync : response.PrepareAsync<RemovalPlan>);
            if (dryRun || preview.Changes.IsEmpty || !call.Request.Approved) return response.Finish(preview);
            expected = preview.Expectation;
        }

        // A confirmed preview already binds the source, write set and displayed facts.
        // Check the application stage itself before the transaction can publish.
        using var output = new TransactionResponse(call.Name, call.Arguments, false, project.Root);
        var result = await RemovalOperation.ExecuteAsync(project, new(planning), configurationDirectory,
            state, now, ResolveTool, Environment.ProcessPath!, expected: expected, cancellation: cancellation,
            prepareOutput: (stage, token) => output.PrepareRemovalAsync(stage, token, review, call.IncludePresentation));
        return output.Finish(result);

        PackwizObservation ResolveTool() => PackwizRefresh.ResolveForConfiguration(configurationDirectory);
    }
}
