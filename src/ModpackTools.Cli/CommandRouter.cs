using ModpackTools.Core;

namespace ModpackTools.Cli;

internal sealed class CommandLineException(Failure failure) : Exception(failure.Message)
{
    internal Failure Failure { get; } = failure;
}

// One entry per accepted grammar. The same entries drive dispatch, long options and
// the usage lines in protocol 1. Editorial descriptions live in Help/catalogue.json.
internal sealed record CommandRoute(string Name, string[] Operations,
    Func<CommandContext, CancellationToken, Task<CommandResult>> Run, string[] Usage,
    string[]? Values = null, string[]? Flags = null);

internal static class CommandRouter
{
    internal static readonly CommandRoute[] Routes =
    [
        new("project", ["list", "current", "use", "status"], Query,
            ["modpack project list", "modpack project current", "modpack project use <id>", "modpack project status"]),
        new("project", ["create"], ProjectCreationCommand.RunAsync,
            ["modpack project create <id> --name <name> --minecraft <version> --loader <loader> [options]"],
            Values: ["name", "minecraft", "loader", "path", "loader-version", "pack-version", "display-version"]),
        new("project", ["register"], ProjectRegistrationCommand.RunAsync,
            ["modpack project register <id> [--path <directory>] [options]"],
            Values: ["path", "display-name", "display-version", "output-name"]),

        new("content", ["list"], ContentListCommand.RunAsync, ["modpack content list [filters]"],
            Values: ["type", "category", "side", "source", "state", "match"], Flags: ["verify"]),
        new("content", ["search"], SearchCommand.RunAsync, ["modpack content search <query> [options]"],
            Values: ["type", "limit"]),
        new("content", ["add"], ContentMutationCommand.RunAsync, ["modpack content add <selector...> [options]"],
            Values: ["category", "enable-at"], Flags: ["strict", "allow-downgrade", "dry-run"]),
        new("content", ["remove"], RemovalCommand.RunAsync, ["modpack content remove <selector...> [options]"],
            Values: ["type"], Flags: ["cascade", "autoremove", "strict", "dry-run", "yes"]),
        new("content", ["versions"], VersionListCommand.RunAsync, ["modpack content versions <selector>"]),
        new("content", ["update"], ContentMutationCommand.RunAsync,
            ["modpack content update <selector...> [options]", "modpack content update --all [options]"],
            Values: ["type", "to"], Flags: ["all", "strict", "allow-downgrade", "dry-run"]),
        new("content", ["pin", "unpin"], PinCommand.RunAsync, ["modpack content pin|unpin <selector...> [options]"],
            Flags: ["dry-run"]),

        new("category", ["list"], Query, ["modpack category list"]),
        new("category", ["create"], CategoryCreationCommand.RunAsync,
            ["modpack category create <id> [--name <name>] [--order <n>]"], Values: ["name", "order"]),
        new("category", ["remove", "assign", "clear"], ClassificationCommand.RunAsync,
            ["modpack category remove <category...> [--clear-assignments]",
             "modpack category assign <category> <mod...>", "modpack category clear <mod...>"],
            Flags: ["dry-run", "clear-assignments"]),

        // These verbs can follow options. Validate them as positional arguments.
        new("resource-pack", [], ResourcePackCommand.RunAsync,
            ["modpack resource-pack enable <selector...> --position <n> [options]",
             "modpack resource-pack move <selector...> --position <n> [options]",
             "modpack resource-pack disable <selector...> [options]"], Values: ["position"], Flags: ["dry-run"]),
        new("mod", [], ModSideCommand.RunAsync, ["modpack mod set-side <client|host|both> <selector...> [options]"],
            Flags: ["dry-run"]),
        new("build", [], BuildCommand.RunAsync, ["modpack build [options]"],
            Flags: ["no-refresh", "keep-old", "open", "raw-log", "strict", "dry-run"]),
        new("diff", [], DiffCommand.RunAsync, ["modpack diff"]),
        new("doctor", [], DoctorCommand.RunAsync, ["modpack doctor [options]"],
            Flags: ["fix", "yes", "dry-run", "strict", "allow-downgrade", "details"]),

        // These commands have stricter, existing protocol grammars for literal values and duplicate options.
        new("config", [], ConfigurationCommand.RunAsync,
            ["modpack config init", "modpack config get <root|packwiz>", "modpack config set root <directory>",
             "modpack config set packwiz <executable|auto>"]),
        new("self-update", [], SelfUpdateCommand.RunAsync,
            ["modpack self-update [--yes]", "modpack self-update --check",
             "modpack self-update --package ZIP --sha256 HASH [--yes] [--allow-downgrade]"])
    ];

    internal static Task<CommandResult> ExecuteAsync(CommandInvocation request, CancellationToken token)
    {
        request.ValidateReview();
        if (request.IsHelp)
            return Task.FromResult(HelpCommand.Run(request.Name, request.Arguments));
        if (request.Command == "--version")
            return Task.FromResult(Version(request));

        var command = request.Command;
        var operation = request.Operation;
        foreach (var route in Routes)
            if (route.Name == command && (route.Operations.Length == 0 || route.Operations.Contains(operation)))
                return route.Run(new CommandContext(request, route), token);

        throw new CommandLineException(Failure.From("Command.Unknown", "Unknown command or operation. Try: modpack --help",
            "InvalidArgument", new TextTarget(request.Name)));
    }

    private static Task<CommandResult> Query(CommandContext context, CancellationToken token) =>
        Task.FromResult(ProjectQuery.Run(context.Request, context.ConfigurationDirectory, token));

    private static CommandResult Version(CommandInvocation request)
    {
        var version = ProductVersion.Read(request.Arguments, request.Options.Project);
        var result = new VersionEnvelope(1, true, request.Name, request.Arguments, new(version));
        return CommandResult.Encode(result, WireJsonContext.Default.VersionEnvelope, version, "Version");
    }
}
