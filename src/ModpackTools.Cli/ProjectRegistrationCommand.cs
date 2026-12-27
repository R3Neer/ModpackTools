using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Projects;

namespace ModpackTools.Cli;

internal static class ProjectRegistrationCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        if (call.Request.Options.Project is not null) throw new DomainException("Option.ForbiddenCombination", "Option '--project' is not valid for this operation", "modpack project register --help", target: call.Request.Options.Project);
        var (values, options) = call.Parse();
        if (values.Count != 1)
        {
            call.RejectBareOptions(values);
            throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", "modpack project register <id> [--path <directory>] [options]",
                targetData: values.Count == 0 ? null : new TextListTarget(values.ToArray()));
        }
        // Root lookup belongs after grammar, and global active project is irrelevant.
        var request = new ProjectRegistrationRequest(values[0], options.GetValueOrDefault("path") ?? Environment.CurrentDirectory,
            options.GetValueOrDefault("display-name"), options.GetValueOrDefault("display-version"), options.GetValueOrDefault("output-name"));
        ProjectRegistration.ValidateRequest(request);
        var root = ConfigurationReader.ReadRoot(configurationDirectory);
        var state = ToolPaths.StateHome;
        using var output = new ProjectRegistrationResponse(call.Name, call.Arguments, root, call.IncludePresentation);
        var result = await ProjectRegistration.ExecuteAsync(root, request, state, cancellation,
            prepareOutput: output.PrepareAsync).ConfigureAwait(false);
        return output.Finish(result);
    }
}
