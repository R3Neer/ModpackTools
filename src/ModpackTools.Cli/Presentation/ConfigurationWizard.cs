using ModpackTools.Core;
using ModpackTools.Core.Data;
using R3Cli;

namespace ModpackTools.Cli.Presentation;

// Collect and review both settings before handing the typed request to the
// configuration command. EOF, Ctrl+C and a negative reply leave no partial file.
internal static class ConfigurationWizard
{
    internal static async Task<CommandResult> RunAsync(HumanTerminal terminal, CancellationToken token)
    {
        if (!HumanTerminal.Interactive) throw ConfigurationCommand.InteractiveRequired();
        var directory = ToolPaths.ConfigurationHome;
        var current = ConfigurationReader.ReadPackwizPath(directory);
        terminal.Show([new Title("ModpackTools setup"),
            new Text("Choose the directory whose immediate subdirectories contain your Packwiz projects.")]);

        var root = await terminal.ReadAsync("Existing project root directory", token);
        if (string.IsNullOrWhiteSpace(root)) throw Cancelled();
        var path = Path.GetFullPath(root);
        if (!Directory.Exists(path))
            throw new DomainException("Configuration.InvalidRoot", "The project root must be an existing directory",
                "run modpack config init and enter an existing directory at the prompt", "ObjectNotFound", path);

        var tool = await terminal.ReadAsync($"Packwiz executable or auto [{current ?? "auto"}]", token);
        if (tool is null) throw Cancelled();
        if (tool.Length == 0) tool = current;
        if (string.Equals(tool, "auto", StringComparison.OrdinalIgnoreCase)) tool = null;
        if (tool is not null) tool = Path.GetFullPath(tool);

        terminal.Show([new Field("Root", HumanViews.Line(path)), new Field("Packwiz", HumanViews.Line(tool ?? "auto")),
            new Field("Configuration", HumanViews.Line(directory))]);
        if (!await terminal.ConfirmAsync("Save these settings?", false, token)) throw Cancelled();
        var result = await ConfigurationCommand.InitializeAsync(new(path, tool), directory, token);
        return result;
    }

    private static DomainException Cancelled() => new("Configuration.Cancelled", "Setup cancelled. No settings were changed",
        "run modpack config init when ready", "OperationStopped");
}
