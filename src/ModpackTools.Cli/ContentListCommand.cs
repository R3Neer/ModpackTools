using System.Text.Json;
using ModpackTools.Core;
using ModpackTools.Core.Diagnostics;
using ModpackTools.Core.Graph;
using ModpackTools.Core.Inventory;
using ModpackTools.Core.Projects;

namespace ModpackTools.Cli;

internal static class ContentListCommand
{
    private const string Usage = "modpack content list [filters]";

    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var (positionals, values) = call.Parse();
        if (positionals.Count != 0)
        {
            call.RejectBareOptions(positionals);
            throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", Usage,
                targetData: positionals.Count == 1 ? new TextTarget(positionals[0]) : new TextListTarget([.. positionals]));
        }
        var project = call.SelectProject();
        ProjectStructure.Assert(project);
        cancellation.ThrowIfCancellationRequested();
        // Keep the raw view's lexical fields and error order. Health consumes semantic
        // install facts only after selection and publication of numbered references.
        var inventory = InventoryReader.Read(project);
        var now = DateTimeOffset.UtcNow;
        var category = values.GetValueOrDefault("category");
        if (category is not null) category = CategorySelector.ResolveFromProject(project.Root, project.Id, configurationDirectory, category, now, true);
        var view = InventoryReferences.Assign(InventorySelector.Select(inventory, new(
            values.GetValueOrDefault("type", "all"), category, values.GetValueOrDefault("side"),
            values.GetValueOrDefault("source"), values.GetValueOrDefault("state", "all"), values.GetValueOrDefault("match"))));
        cancellation.ThrowIfCancellationRequested();
        InventoryReferenceCache.Write(configurationDirectory, view, now);
        var health = await ProjectHealth.ReadAsync(project, configurationDirectory, now, values.ContainsKey("verify"), cancellation: cancellation).ConfigureAwait(false);
        var selectedProject = PublicProject.From(project);
        using var output = new NativeOutputBuffer("Content list", "use narrower content filters");
        using (var writer = new Utf8JsonWriter(output, new() { MaxDepth = 256 }))
        {
            ResponseJson.BeginData(writer, call.Name, call.Arguments);
            writer.WritePropertyName("project");
            JsonSerializer.Serialize(writer, selectedProject, WireJsonContext.Default.PublicProject);
            writer.WriteStartObject("summary");
            writer.WriteNumber("mods", inventory.Mods.Length);
            writer.WriteNumber("resources_enabled", inventory.ResourceView.Active.Length);
            writer.WriteNumber("resources_disabled", inventory.ResourceView.Inactive.Length);
            writer.WriteNumber("shaders", inventory.Shaders.Length);
            writer.WriteEndObject();
            ResponseJson.Health(writer, health.Report);
            Inventory(writer, view);
            var presentation = call.IncludePresentation ? new InventoryPresentation("inventory",
                InventoryPresentation.Group(view), [.. HealthDisplay.Read(health.Report, false, new(), compact: true)]) : null;
            ResponseJson.EndData(writer, presentation, WireJsonContext.Default.InventoryPresentation);
        }
        cancellation.ThrowIfCancellationRequested();
        return output.Finish(new InventoryView(selectedProject, view, health.Report));
    }

    private static void Inventory(Utf8JsonWriter writer, NumberedInventorySelection view)
    {
        writer.WriteStartObject("inventory");
        Strings(writer, "filters", view.Selection.Filters);
        Strings(writer, "included_types", view.Selection.IncludedTypes.Select(PublicInventoryItem.TypeName));
        writer.WriteNumber("total_matches", view.Selection.TotalMatches);
        writer.WriteStartArray("items");
        foreach (var item in view.Mods) WriteItem(writer, PublicInventoryItem.From(item.Item, number: item.Number));
        Resources(writer, view);
        foreach (var item in view.Shaders) WriteItem(writer, PublicInventoryItem.From(item.Item, number: item.Number));
        writer.WriteEndArray();
        writer.WriteEndObject();

        // Protocol 1 also projects the selected resource rows in their own section.
        if (view.Selection.TotalMatches != 0 && view.Selection.IncludedTypes.Contains(ContentKind.ResourcePack) &&
            (view.Selection.Filters.IsEmpty || view.ActiveResources.Length + view.InactiveResources.Length != 0))
        {
            writer.WriteStartArray("resource_packs");
            Resources(writer, view);
            writer.WriteEndArray();
        }
    }

    private static void Resources(Utf8JsonWriter writer, NumberedInventorySelection view)
    {
        foreach (var item in view.ActiveResources)
            WriteItem(writer, PublicInventoryItem.From(item.Item, item.Number));
        foreach (var item in view.InactiveResources)
            WriteItem(writer, PublicInventoryItem.From(item.Item, "inactive", item.Number));
    }

    private static void WriteItem(Utf8JsonWriter writer, PublicInventoryItem item) =>
        JsonSerializer.Serialize(writer, item, WireJsonContext.Default.PublicInventoryItem);

    private static void Strings(Utf8JsonWriter writer, string name, IEnumerable<string> values)
    {
        writer.WriteStartArray(name);
        foreach (var value in values) writer.WriteStringValue(value);
        writer.WriteEndArray();
    }
}
