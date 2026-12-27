using System.Globalization;
using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Resolution;

namespace ModpackTools.Cli;

internal static class CategoryCreationCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var (values, options) = call.Parse();
        if (values.Count != 1)
        {
            call.RejectBareOptions(values);
            throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", "modpack category create <id> [--name <name>] [--order <n>]");
        }
        var project = call.SelectProject();
        int? order = null;
        if (options.TryGetValue("order", out var orderText))
        {
            if (!int.TryParse(orderText, NumberStyles.Integer, CultureInfo.CurrentCulture, out var parsed)) throw new DomainException("Option.InvalidOrder", $"Category order '{orderText}' is not an integer", "--order <integer>", target: orderText);
            order = parsed;
        }
        var state = ToolPaths.StateHome;
        using var output = new CategoryCreationResponse(call.Name, call.Arguments, project.Root);
        var result = await CategoryCreation.ExecuteAsync(project, new(values[0], options.GetValueOrDefault("name"), order), configurationDirectory,
            state, DateTimeOffset.UtcNow, cancellation: cancellation, prepareOutput: output.PrepareAsync).ConfigureAwait(false);
        return output.Finish(result);
    }
}
