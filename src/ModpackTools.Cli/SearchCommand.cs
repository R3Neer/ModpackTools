using System.Globalization;
using System.Text.Json;
using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Providers;

namespace ModpackTools.Cli;

internal static class SearchCommand
{
    private const string Usage = "modpack content search <query> [--type <type>] [--limit <1-50>]";

    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var (positionals, values) = call.Parse();
        if (positionals.Count is < 1 or > 100)
            throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", Usage,
                targetData: positionals.Count == 1 ? new TextTarget(positionals[0]) : positionals.Count == 0 ? null : new TextListTarget(positionals.ToArray()));
        var project = string.IsNullOrEmpty(call.Request.Options.Project) && string.IsNullOrEmpty(call.Request.ActiveProject)
            ? null : call.SelectProject();
        var limit = 10;
        if (values.TryGetValue("limit", out var rawLimit) && (!int.TryParse(rawLimit, NumberStyles.Integer, CultureInfo.InvariantCulture, out limit) || limit is < 1 or > 50))
            throw new DomainException("Option.InvalidLimit", $"Option '--limit' must be an integer from 1 through 50; received '{rawLimit}'", "--limit <1-50>", target: rawLimit);
        var query = string.Join(' ', positionals);
        var view = await ProviderSearch.ReadAsync(query, values.GetValueOrDefault("type", "all"), limit, project, configurationDirectory,
            DateTimeOffset.UtcNow, cancellation: cancellation).ConfigureAwait(false);
        var envelope = new SearchEnvelope(1, true, call.Name, call.Arguments, new(project is null ? null : PublicProject.From(project),
            new(view.Query, view.Type, view.Results.TotalHits, view.Results.Items.Select(PublicSearchHit.From).ToArray())));
        using var output = new NativeOutputBuffer("Search results", "use a smaller search result limit");
        using (var writer = new Utf8JsonWriter(output)) JsonSerializer.Serialize(writer, envelope, WireJsonContext.Default.SearchEnvelope);
        cancellation.ThrowIfCancellationRequested();
        return output.Finish(envelope.Data.Search);
    }
}
