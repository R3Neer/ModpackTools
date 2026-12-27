using System.Collections.Immutable;
using System.Globalization;
using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Inventory;
using ModpackTools.Core.Processes;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Resolution;

namespace ModpackTools.Cli;

internal static class ContentMutationCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var request = Bind(call);
        var project = call.SelectProject();
        var state = ToolPaths.StateHome;
        using var output = new TransactionResponse(call.Name, call.Arguments, request.DryRun, project.Root);
        var result = await ContentOperation.ExecuteAsync(project, request, configurationDirectory, state, DateTimeOffset.UtcNow,
            ResolveTool, Environment.ProcessPath!, cancellation: cancellation, prepareOutput: call.IncludePresentation ? output.PrepareContentAsync : output.PrepareAsync<ContentPlan>).ConfigureAwait(false);
        return output.Finish(result);
        PackwizObservation ResolveTool() => PackwizRefresh.ResolveForConfiguration(configurationDirectory);
    }

    internal static ContentOperationRequest Bind(CommandContext call)
    {
        var operation = call.Arguments[0].ToLowerInvariant() switch
        { "add" => ContentPlanOperation.Add, "update" => ContentPlanOperation.Update, _ => throw new ArgumentException("Unknown mutation.") };
        var (positionals, options) = call.Parse();
        if (operation == ContentPlanOperation.Add && positionals.Count == 0)
            throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax",
                $"modpack content {call.Arguments[0]} <selector...> [options]");
        if (operation == ContentPlanOperation.Add && positionals.Contains("category", StringComparer.InvariantCultureIgnoreCase))
            throw Error("MissingPrefix", "Option 'category' must start with '--'", "--category");
        if (operation == ContentPlanOperation.Update && (options.ContainsKey("all") ? positionals.Count != 0 : positionals.Count == 0))
            throw Error("ForbiddenCombination", "Specify selectors or --all", "modpack content update --help");
        if (operation == ContentPlanOperation.Update && options.ContainsKey("to") && (options.ContainsKey("all") || positionals.Count != 1))
            throw Error("VersionTargetConflict", "--to requires exactly one selector", "modpack content update <selector> --to <version>");
        int? enableAt = null;
        if (options.TryGetValue("enable-at", out var enable))
        {
            if (!int.TryParse(enable, NumberStyles.Integer, CultureInfo.InvariantCulture, out var position) || position < 1)
                throw Error("InvalidPosition", "Enable position must be a positive integer", "--enable-at <n>");
            enableAt = position;
        }
        return new(new(operation, positionals.ToImmutableArray(), options.ContainsKey("all"), options.GetValueOrDefault("type") ?? "all",
            options.GetValueOrDefault("to"), options.ContainsKey("strict"), options.ContainsKey("allow-downgrade")),
            options.ContainsKey("dry-run"), options.GetValueOrDefault("category"), enableAt);
    }
    private static DomainException Error(string id, string message, string hint, string? target = null) => new("Option." + id, message, hint, target: target);
}
