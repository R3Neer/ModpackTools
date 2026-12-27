using ModpackTools.Core.Diagnostics;
using ModpackTools.Core.Graph;
using ModpackTools.Core.Inventory;
using R3Cli;
using static ModpackTools.Cli.Presentation.HumanViews;

namespace ModpackTools.Cli.Presentation;

internal static class ContentViews
{
    internal static IEnumerable<IComponent> Inventory(InventoryView inventory)
    {
        var view = inventory.Selection;
        foreach (var item in Project(inventory.Project)) yield return item;
        foreach (var item in Health(inventory.Health)) yield return item;
        if (!view.Selection.Filters.IsEmpty)
            yield return new Field("Filters", string.Join(" · ", view.Selection.Filters.Select(Line)));
        yield return new Field("Matches", view.Selection.TotalMatches);
        if (view.Selection.TotalMatches == 0)
        {
            yield return new Info("No matching content.");
            yield break;
        }
        foreach (var item in InventoryRows(view, selectable: true)) yield return item;
        if (!view.References.IsEmpty)
            yield return new Info("Use these numbers with commands for installed content. To add content by number, use the results from content search.");
    }

    private static IEnumerable<IComponent> InventoryRows(NumberedInventorySelection view, bool selectable)
    {
        foreach (var group in InventoryPresentation.Group(view))
        {
            yield return EntrySection($"Mods · {Line(group.Name)}", group.Rows.Length, selectable,
                ["Mod", "Side", "Source", "Pinned", "Filename"], group.Rows.Select(row =>
                {
                    var mod = view.Mods[row.Index];
                    var name = row.InvalidCategory is null ? mod.Item.Name : $"{mod.Item.Name} (unknown category {row.InvalidCategory})";
                    return new Row(mod.Number, name, row.Side, mod.Item.Source.ToString(),
                        mod.Item.Pinned == true ? "yes" : "", mod.Item.Filename);
                }));
        }
        if (!view.ActiveResources.IsEmpty)
            yield return EntrySection("Active resource packs", view.ActiveResources.Length, selectable,
                ["Resource pack", "Priority", "Source", "Filename"], view.ActiveResources.Select(row =>
                    new Row(row.Number, row.Item.Name, row.Item.Priority, row.Item.Source switch
                    {
                        ActiveResourceSource.Builtin => "Built-in",
                        ActiveResourceSource.Missing => "File not found",
                        _ => row.Item.Source.ToString()
                    }, row.Item.Filename)));
        if (!view.InactiveResources.IsEmpty)
            yield return Files("Inactive resource packs", view.InactiveResources, selectable);
        if (!view.Shaders.IsEmpty) yield return Files("Shaders", view.Shaders, selectable);
    }

    private static Section Files(string title, IReadOnlyCollection<NumberedPhysical> files, bool selectable) =>
        EntrySection(title, files.Count, selectable, ["Name", "Source", "Filename"], files.Select(row =>
            new Row(row.Number, row.Item.Name, row.Item.Source.ToString(), row.Item.Filename)));

    private static Section EntrySection(string title, int count, bool selectable, string[] headers, IEnumerable<Row> entries)
    {
        // Column zero holds a transient selection number. Published builds hide it.
        var columns = headers.Select((header, i) => new Column(header, i + 1));
        if (selectable) columns = columns.Prepend(new Column("#", 0));
        return new(title, count, new Table(columns, entries));
    }

    private static IEnumerable<IComponent> Health(GraphReport report)
    {
        var summary = report.Errors.Length > 0 ? $"{report.Errors.Length} dependency issues"
            : report.Unknown.Length > 0 ? "Incomplete verification"
            : report.Warnings.Length > 0 ? $"Verified with {report.Warnings.Length} warnings" : "Healthy";
        yield return new Field("Health", summary);
        foreach (var item in HealthDisplay.Read(report, false, new(), compact: true))
            yield return Status(item.Status, item.Text);
    }

    internal static IEnumerable<IComponent> Changes(ChangesView changes)
    {
        var result = changes.Transaction;
        yield return result.Applied ? new Success($"Applied {result.ChangeCount} changes.")
            : result.ChangeCount == 0 ? new Info("No changes needed.")
            : new Info(result.DryRun ? "Dry run. No changes applied." : "Review the proposed changes.");
        if (!result.Applied && changes.Removal is { } removal)
        {
            yield return Rows(["Remove", "Version", "Reason"],
                removal.Items.Select(item => new Row(item.Name, item.VersionId, item.Reason)), "Nothing to remove.");
            foreach (var item in removal.HealthItems) yield return Status(item.Status, item.Text);
        }
        if (changes.Plan is { } plan)
        {
            yield return Plan(plan.Items);
            foreach (var item in plan.HealthItems) yield return Status(item.Status, item.Text);
        }
        if (result.ChangeCount > 0)
            yield return new Table(["Action", "Path", "Reason"], result.Changes.Select(item =>
                new Row(item.Action, item.Path, item.Reason)));
        if (changes.Resources is { Length: > 0 } resources)
            yield return new Table(["#", "Resource pack", "State", "Priority"], resources.Select(item =>
                new Row(item.Number, item.Name, item.State, item.Priority)));
        foreach (var item in Diagnostics(result.Diagnostics)) yield return item;
    }

    internal static IComponent Plan(ContentChangePresentation[] items) =>
        Rows(["Name", "Before", "After", "Reason"],
            items.Select(item => new Row(item.Name, item.Previous, item.Next, item.Reason)), "No content changes.");

    internal static IEnumerable<IComponent> Build(BuildView view)
    {
        var result = view.Build;
        yield return result.DryRun ? new Info("Build dry run. No archive published.") : new Success("Build published.");
        yield return new Field("Project", result.Inventory.Project.Id);
        yield return new Field("Output", Line(result.Path));
        if (!result.DryRun)
        {
            yield return new Field("Bytes", result.Size);
            yield return new Field("Duration", $"{result.Duration.TotalSeconds:0.00} s");
            var mods = result.Inventory.Mods;
            int client = mods.Count(item => item.Side == "client");
            int host = mods.Count(item => item.Side == "server");
            int both = mods.Count(item => item.Side == "both");
            yield return new Field("Mods", $"{mods.Length} ({client} client, {host} host, {both} both, {mods.Length - client - host - both} unknown)");
            yield return new Field("Active resource packs", result.Inventory.ResourceView.Active.Length);
            yield return new Field("Shaders", result.Inventory.Shaders.Length);
        }
        foreach (var item in Health(result.Health)) yield return item;
        if (!result.DryRun)
        {
            if (view.ShowLog && !result.Log.IsEmpty)
            {
                yield return new Title("Packwiz log");
                foreach (var line in result.Log) yield return new Text(line);
            }
            var inventory = InventoryReferences.Assign(InventorySelector.Select(result.Inventory, new()));
            foreach (var item in InventoryRows(inventory, selectable: false)) yield return item;
        }
        foreach (var item in Diagnostics(view.Diagnostics)) yield return item;
    }

    internal static IEnumerable<IComponent> Diff(DiffView view)
    {
        var changes = view.Diff.Comparison;
        yield return new Field("Project", view.Project.Id);
        yield return new Field("Baseline", Line(view.Diff.BaselinePath));
        yield return new Field("Built", view.Diff.BaselineUtc.ToString("u"));
        if (changes.Total != 0) yield return new Field("Differences", changes.Total);
        yield return Rows(["Change", "Kind", "Path"],
            changes.Added.Select(item => new Row("Added", item.Kind, item.Path))
            .Concat(changes.Removed.Select(item => new Row("Removed", item.Kind, item.Path)))
            .Concat(changes.Changed.Select(item => new Row("Changed", item.Kind, item.Path))),
            "No changes since the selected build.");
        foreach (var item in Diagnostics(view.Diagnostics)) yield return item;
    }
}
