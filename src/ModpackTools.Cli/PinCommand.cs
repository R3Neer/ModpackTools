using System.Collections.Immutable;
using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Processes;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Resolution;

namespace ModpackTools.Cli;

internal static class PinCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var (selectors, options) = call.Parse();
        var dryRun = options.ContainsKey("dry-run");
        if (selectors.Count == 0) throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", $"modpack content {call.Arguments[0]} <selector...>");
        var project = call.SelectProject();
        var state = ToolPaths.StateHome;
        using var output = new TransactionResponse(call.Name, call.Arguments, dryRun, project.Root);
        var result = await ContentPinning.ExecuteAsync(project, new(selectors.ToImmutableArray(), call.Arguments[0].Equals("pin", StringComparison.OrdinalIgnoreCase), dryRun),
            configurationDirectory, state, DateTimeOffset.UtcNow, ResolveTool, Environment.ProcessPath!, cancellation: cancellation,
            prepareOutput: output.PrepareAsync<ImmutableArray<string>>).ConfigureAwait(false);
        return output.Finish(result);

        PackwizObservation ResolveTool() => PackwizRefresh.ResolveForConfiguration(configurationDirectory);
    }
}
