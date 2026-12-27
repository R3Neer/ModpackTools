using System.Text.Json;
using System.Text.Json.Serialization;
using ModpackTools.Core;

namespace ModpackTools.Cli;

internal sealed record HelpItem(string Label, string Description);

// Keep shared options in one place. Protocol 1 expects complete, ordered option
// lists in every topic, including clients which render the help themselves.
internal sealed record HelpSource(string Product, string Description, string Invocation, string[] Groups,
    string[] Usage, [property: JsonPropertyName("global-items")] Dictionary<string, HelpItem> GlobalItems,
    string[] Notes, HelpEntry[] Commands)
{
    internal HelpCatalogue Assemble() => new(Product, ProductVersion.Current.Version, Description, Invocation,
        Groups, Usage, [.. GlobalItems.Values], Notes, [.. Commands.Select(WithOptions)]);

    private HelpEntry WithOptions(HelpEntry entry)
    {
        var common = GlobalItems.Where(item => item.Key switch
        {
            "version" => false,
            "project" => entry.Name is not ("config" or "self-update"),
            _ => true
        });
        return entry with { Items = [.. entry.Items, .. common.Select(item => item.Value)] };
    }
}

internal sealed record HelpEntry(string Name, string Group, string Summary, string Description,
    [property: JsonPropertyOrder(1)] HelpItem[] Items, [property: JsonPropertyOrder(2)] string[] Notes,
    [property: JsonPropertyOrder(3)] string[] Examples)
{
    public string[] Usage { get; } = [.. CommandRouter.Routes.Where(route => route.Name == Name).SelectMany(route => route.Usage)];
}
internal sealed record HelpCatalogue(string Product, string Version, string Description, string Invocation,
    string[] Groups, string[] Usage, [property: JsonPropertyName("global-items")] HelpItem[] GlobalItems,
    string[] Notes, HelpEntry[] Commands);
internal sealed record HelpSelection(string? Command);
internal sealed record HelpData([property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] HelpSelection? Help);
internal sealed record HelpPresentation(HelpCatalogue Help, string Topic);
internal sealed record HelpEnvelope(int SchemaVersion, bool Ok, string Command, string[] Arguments, HelpData Data, HelpPresentation Presentation);

internal static class HelpCommand
{
    public static bool Applies(string command, string[] arguments) => command.Length == 0 || command.Equals("--help", StringComparison.OrdinalIgnoreCase)
        || arguments.Contains("--help", StringComparer.OrdinalIgnoreCase);

    public static CommandResult Run(string command, string[] arguments)
    {
        using var resource = typeof(HelpCommand).Assembly.GetManifestResourceStream("ModpackTools.HelpCatalogue")
            ?? throw new InvalidOperationException("Embedded help catalogue is missing.");
        var source = JsonSerializer.Deserialize(resource, WireJsonContext.Default.HelpSource)
            ?? throw new InvalidOperationException("Embedded help catalogue is invalid.");
        var catalogue = source.Assemble();
        var global = command.Length == 0 || command.Equals("--help", StringComparison.OrdinalIgnoreCase);
        if (global && arguments.Length != 0)
            throw new DomainException("Command.InvalidArguments", "The global help option does not accept additional arguments", "modpack --help",
                targetData: arguments.Length == 1 ? new TextTarget(arguments[0]) : new TextListTarget(arguments));
        var topic = global ? "" : command.ToLowerInvariant();
        if (!global && !catalogue.Commands.Any(entry => entry.Name == topic))
            throw new DomainException("Command.Unknown", $"Command '{command}' is not recognized", "modpack --help", target: command);
        Validate(catalogue);
        var result = new HelpEnvelope(1, true, command, arguments, new(global ? new(null) : null), new(catalogue, topic));
        using var output = new NativeOutputBuffer("Help", "use the packaged command catalogue");
        JsonSerializer.Serialize(output, result, WireJsonContext.Default.HelpEnvelope);
        return output.Finish(result.Presentation);
    }

    private static void Validate(HelpCatalogue value)
    {
        if (string.IsNullOrWhiteSpace(value.Product) || string.IsNullOrWhiteSpace(value.Invocation) || string.IsNullOrWhiteSpace(value.Description)
            || value.Commands.Length is 0 or > 100 || value.Groups.Distinct(StringComparer.Ordinal).Count() != value.Groups.Length
            || value.Commands.Select(entry => entry.Name).Distinct(StringComparer.OrdinalIgnoreCase).Count() != value.Commands.Length
            || value.Commands.Any(entry => !value.Groups.Contains(entry.Group, StringComparer.Ordinal) || entry.Name.Length == 0
                || entry.Summary.Length == 0 || entry.Description.Length == 0 || entry.Usage.Length == 0
                || entry.Items.Any(item => item.Label.Length == 0 || item.Description.Length == 0)))
            throw new InvalidOperationException("Embedded command catalogue violates its typed contract.");
    }
}
