using ModpackTools.Core;
using ModpackTools.Core.Diagnostics;

namespace ModpackTools.Cli;

internal sealed class CommandLineException(Failure failure) : Exception(failure.Message)
{
    internal Failure Failure { get; } = failure;
}

internal static class CommandRouter
{
    internal static async Task<CommandResult> ExecuteAsync(CommandInvocation request, CancellationToken token)
    {
        request.ValidateReview();
        var name = request.Name;
        var args = request.Arguments;
        if (request.IsHelp)
            return HelpCommand.Run(name, args);

        var project = request.Options.Project;
        var active = request.ActiveProject;
        var present = !request.Options.NoHuman;
        var directory = ToolPaths.ConfigurationHome;
        return (request.Command, request.Operation) switch
        {
            ("--version", _) => Version(name, args, project),
            ("project", "create") => await ProjectCreationCommand.RunAsync(name, args, project, directory, token, present),
            ("project", "register") => await ProjectRegistrationCommand.RunAsync(name, args, project, directory, token, present),
            ("project", "status" or "list" or "use" or "current") or ("category", "list")
                => ProjectQuery.Run(request, directory, token),
            ("content", "list") => await ContentListCommand.RunAsync(name, args, project, active, directory, token, present),
            ("content", "search") => await SearchCommand.RunAsync(name, args, project, active, directory, token),
            ("content", "versions") => await VersionListCommand.RunAsync(name, args, project, active, directory, token),
            ("content", "add" or "update") => await ContentMutationCommand.RunAsync(name, args, project, active, directory, token, present),
            ("content", "pin" or "unpin") => await PinCommand.RunAsync(name, args, project, active, directory, token),
            ("content", "remove") => await RemovalCommand.RunAsync(name, args, project, active, directory, token, present, request.ReviewToken),
            ("category", "create") => await CategoryCreationCommand.RunAsync(name, args, project, active, directory, token),
            ("category", "assign" or "clear" or "remove") => await ClassificationCommand.RunAsync(name, args, project, active, directory, token),
            ("mod", _) => await ModSideCommand.RunAsync(name, args, project, active, directory, token),
            ("resource-pack", _) => await ResourcePackCommand.RunAsync(name, args, project, active, directory, token),
            ("build", _) => await BuildCommand.RunAsync(name, args, project, active, directory, token, present),
            ("diff", _) => await DiffCommand.RunAsync(name, args, project, active, directory, token, present),
            ("config", _) => await ConfigurationCommand.RunAsync(name, args, project, directory, token, present),
            ("doctor", _) => await DoctorCommand.RunAsync(name, args, project, active, directory, token,
                request.DoctorScope ?? DoctorRepairScope.All, present, request.ReviewToken),
            ("self-update", _) => await SelfUpdateCommand.RunAsync(name, args, project, request.ReviewToken, present, token),
            _ => throw new CommandLineException(Failure.From("Command.Unknown", "Unknown command or operation. Try: modpack --help",
                "InvalidArgument", new TextTarget(name)))
        };
    }

    private static CommandResult Version(string command, string[] args, string? project)
    {
        var version = ProductVersion.Read(args, project);
        var result = new VersionEnvelope(1, true, command, args, new(version));
        return CommandResult.Encode(result, WireJsonContext.Default.VersionEnvelope, version, "Version");
    }
}
