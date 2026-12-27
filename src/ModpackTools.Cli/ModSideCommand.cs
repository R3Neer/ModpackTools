using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Processes;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Resolution;

namespace ModpackTools.Cli;

internal static class ModSideCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var (values, options) = call.Parse();
        var dryRun = options.ContainsKey("dry-run");
        if (values.Count < 3) throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", "modpack mod set-side <client|host|both> <selector...>",
            targetData: values.Count switch { 0 => null, 1 => new TextTarget(values[0]), _ => new TextListTarget(values.ToArray()) });
        if (!values[0].Equals("set-side", StringComparison.OrdinalIgnoreCase)) throw new DomainException("Content.UnknownModOperation", $"Mod operation '{values[0]}' is not recognized", "modpack mod --help");
        var project = call.SelectProject();
        var state = ToolPaths.StateHome;
        using var output = new TransactionResponse(call.Name, call.Arguments, dryRun, project.Root);
        var result = await ModSideOperation.ExecuteAsync(project, new([.. values.Skip(2)], values[1], dryRun), configurationDirectory, state, DateTimeOffset.UtcNow,
            ResolveTool, Environment.ProcessPath!, cancellation: cancellation, prepareOutput: output.PrepareAsync<string>).ConfigureAwait(false);
        return output.Finish(result);
        PackwizObservation ResolveTool() => PackwizRefresh.ResolveForConfiguration(configurationDirectory);
    }
}
