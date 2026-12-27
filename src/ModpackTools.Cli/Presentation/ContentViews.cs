using ModpackTools.Core.Diagnostics;
using ModpackTools.Core.Inventory;
using R3Cli;
using static ModpackTools.Cli.Presentation.HumanViews;

namespace ModpackTools.Cli.Presentation;

internal static class ContentViews
{
    internal static IEnumerable<IComponent> Inventory(InventoryView inventory)
    {
        var view = inventory.Selection;
        yield return new Title(Line(inventory.Project.Name ?? inventory.Project.Id));
        if (view.Mods.IsEmpty && view.Shaders.IsEmpty && view.ActiveResources.IsEmpty && view.InactiveResources.IsEmpty)
            yield return new Info("No matching content.");
        foreach (var group in InventoryPresentation.Group(view))
        {
            yield return new Section(Line(group.Name), group.Rows.Length,
                new Table(["#", "Mod", "Side", "Source", "Pinned"], group.Rows.Select(row =>
                {
                    var mod = view.Mods[row.Index];
                    var name = row.InvalidCategory is null ? mod.Item.Name : $"{mod.Item.Name} (unknown category {row.InvalidCategory})";
                    return new Row(mod.Number, name, row.Side, mod.Item.Source.ToString(), mod.Item.Pinned == true ? "yes" : "");
                })));
        }
        if (!view.ActiveResources.IsEmpty)
            yield return new Section("Active resource packs", view.ActiveResources.Length,
                new Table(["#", "Resource pack", "Priority"], view.ActiveResources.Select(row =>
                    new Row(row.Number, row.Item.Name, row.Item.Priority))));
        if (!view.InactiveResources.IsEmpty) yield return Files("Inactive resource packs", view.InactiveResources);
        if (!view.Shaders.IsEmpty) yield return Files("Shaders", view.Shaders);
        foreach (var item in HealthDisplay.Read(inventory.Health, false, new(), compact: true))
            yield return Status(item.Status, item.Text);
    }

    private static Section Files(string title, IEnumerable<NumberedPhysical> files) =>
        new(title, new Table(["#", "Name", "Source", "Filename"], files.Select(row =>
            new Row(row.Number, row.Item.Name, row.Item.Source.ToString(), row.Item.Filename))));

    internal static IEnumerable<IComponent> Changes(ChangesView changes)
    {
        var result = changes.Transaction;
        yield return result.Applied ? new Success($"Applied {result.ChangeCount} changes.")
            : result.ChangeCount == 0 ? new Info("No changes needed.")
            : new Info(result.DryRun ? "Dry run. No changes applied." : "Review the proposed changes.");
        if (changes.Removal is { } removal)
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
            yield return new Field("Duration", result.Duration);
            if (view.ShowLog)
                foreach (var line in result.Log) yield return new Text(line);
        }
        foreach (var item in HealthDisplay.Read(result.Health, false, new(), compact: true))
            yield return Status(item.Status, item.Text);
        foreach (var item in Diagnostics(view.Diagnostics)) yield return item;
    }

    internal static IEnumerable<IComponent> Diff(DiffView view)
    {
        var changes = view.Diff.Comparison;
        yield return new Field("Project", view.Project.Id);
        yield return new Field("Baseline", Line(view.Diff.BaselinePath));
        yield return new Field("Built", view.Diff.BaselineUtc.ToString("u"));
        yield return Rows(["Change", "Kind", "Path"],
            changes.Added.Select(item => new Row("Added", item.Kind, item.Path))
            .Concat(changes.Removed.Select(item => new Row("Removed", item.Kind, item.Path)))
            .Concat(changes.Changed.Select(item => new Row("Changed", item.Kind, item.Path))),
            "No changes since the selected build.");
        foreach (var item in Diagnostics(view.Diagnostics)) yield return item;
    }
}
