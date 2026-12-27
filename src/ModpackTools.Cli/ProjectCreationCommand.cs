using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Processes;
using ModpackTools.Core.Projects;

namespace ModpackTools.Cli;

internal static class ProjectCreationCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        if (call.Request.Options.Project is not null) throw new DomainException("Option.ForbiddenCombination", "Option '--project' is not valid for this operation", "modpack project create --help", target: call.Request.Options.Project);
        var (values, options) = call.Parse();
        if (values.Count != 1)
        {
            call.RejectBareOptions(values);
            throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", "modpack project create <id> --name <name> --minecraft <version> --loader <fabric|quilt|forge|neoforge>",
                targetData: values.Count == 0 ? null : new TextListTarget(values.ToArray()));
        }
        foreach (var required in new[] { "name", "minecraft", "loader" })
            if (!options.ContainsKey(required)) throw new DomainException("Option.Required", $"Required option '--{required}' is missing", "modpack project --help", target: required);
        var request = new ProjectCreationRequest(values[0], options["name"], options["minecraft"], options["loader"], options.GetValueOrDefault("loader-version"),
            options.GetValueOrDefault("path"), options.GetValueOrDefault("pack-version") ?? "0.1.0", options.GetValueOrDefault("display-version"));
        ProjectCreation.ValidateRequest(request);
        var root = ConfigurationReader.ReadRoot(configurationDirectory);
        using var output = new ProjectCreationResponse(call.Name, call.Arguments, root, call.IncludePresentation);
        var result = await ProjectCreation.ExecuteAsync(root, request, new(false, null, "unresolved", null), Environment.ProcessPath!, cancellation: cancellation,
            prepareOutput: output.PrepareAsync,
            resolveTool: () => PackwizRefresh.ResolveForConfiguration(configurationDirectory)).ConfigureAwait(false);
        return output.Finish(result);
    }
}
