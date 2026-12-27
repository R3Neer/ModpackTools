using System.Collections.Immutable;
using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Resolution;

namespace ModpackTools.Cli;

internal static class ClassificationCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var remove = call.Arguments[0].Equals("remove", StringComparison.OrdinalIgnoreCase);
        var assign = call.Arguments[0].Equals("assign", StringComparison.OrdinalIgnoreCase);
        var (values, options) = call.Parse();
        var dryRun = options.ContainsKey("dry-run");
        var clearAssignments = options.ContainsKey("clear-assignments");
        if (values.Count < (assign ? 2 : 1)) throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", $"modpack category {call.Arguments[0]} <selectors...>");
        if (clearAssignments && !remove) throw new DomainException("Option.ForbiddenCombination", "--clear-assignments is only valid for category remove", "modpack category remove --help");
        var project = call.SelectProject();
        var state = ToolPaths.StateHome;
        if (remove)
        {
            using var removalOutput = new TransactionResponse(call.Name, call.Arguments, dryRun, project.Root);
            var removed = await CategoryRemoval.ExecuteAsync(project, new(values.ToImmutableArray(), clearAssignments, dryRun), configurationDirectory, state, DateTimeOffset.UtcNow,
                cancellation: cancellation, prepareOutput: removalOutput.PrepareAsync<ImmutableArray<string>>).ConfigureAwait(false);
            return removalOutput.Finish(removed);
        }
        var request = new ContentClassificationRequest(values.Skip(assign ? 1 : 0).ToImmutableArray(), assign ? values[0] : "unclassified", dryRun);
        using var output = new TransactionResponse(call.Name, call.Arguments, dryRun, project.Root);
        var result = await ContentClassification.ExecuteAsync(project, request, configurationDirectory, state, DateTimeOffset.UtcNow,
            cancellation: cancellation, prepareOutput: output.PrepareAsync<string>).ConfigureAwait(false);
        return output.Finish(result);
    }
}
