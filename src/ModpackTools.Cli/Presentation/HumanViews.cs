using ModpackTools.Core;
using ModpackTools.Core.Diagnostics;
using R3Cli;

namespace ModpackTools.Cli.Presentation;

internal static class HumanViews
{
    internal static IEnumerable<IComponent> Describe(ResultView view) => view switch
    {
        HelpPresentation help => HelpPage.Describe(help),
        VersionInfo version => [new Text($"ModpackTools {version.Version}")],
        ProjectList projects => Projects(projects),
        SessionEnvelope session => Session(session),
        ProjectStatusData status => [
            .. Project(status.Project),
            new Field("Mods", status.Summary.Mods),
            new Field("Resource packs", $"{status.Summary.ResourcesEnabled} active, {status.Summary.ResourcesDisabled} inactive"),
            new Field("Shaders", status.Summary.Shaders)],
        ProjectCreationPresentation created => [
            new Success($"Created project {created.Project.Id}."), .. Project(created.Project),
            NextProjectCommand(created.Project),
            .. Diagnostics(created.Diagnostics)],
        ProjectRegistrationPresentation registered => [
            new Success($"Registered project {registered.Project.Id}."), .. Project(registered.Project),
            .. registered.CreatedFiles.Select(path => new Field("Created", Line(path))),
            NextProjectCommand(registered.Project), .. Diagnostics(registered.Diagnostics)],
        CategoryListData data => [
            new Title(Line(data.Categories.Project.Id)),
            Rows(["#", "ID", "Category", "Mods", "Order"], data.Categories.Items.Select(item =>
                new Row(item.Number, item.Id, item.Name, item.ModCount, item.Order)), "No categories."),
            .. Diagnostics(data.Diagnostics)],
        SearchData search => Search(search),
        VersionListData versions => Versions(versions),
        InitialConfiguration values => [
            new Success("Configuration saved."), new Field("Root", Line(values.Root)), new Field("Packwiz", Line(values.Packwiz ?? "auto")),
            new Info("Run modpack doctor to check your setup.")],
        ConfigurationPresentation setting => setting.Source is null
            ? [new Field(setting.Name, Line(setting.Value))]
            : [new Field(setting.Name, Line(setting.Value)), new Field("Source", setting.Source)],
        SelfUpdatePresentation update => Update(update),
        InventoryView inventory => ContentViews.Inventory(inventory),
        ChangesView changes => ContentViews.Changes(changes),
        DoctorView doctor => Doctor(doctor),
        BuildView build => ContentViews.Build(build),
        DiffView diff => ContentViews.Diff(diff)
    };

    internal static IEnumerable<IComponent> Project(PublicProject project) => [
        new Title(Line(project.Name ?? project.Id)),
        new Field("ID", project.Id), new Field("Version", Line(project.Version)),
        new Field("Minecraft", Line(project.Minecraft)),
        new Field("Loader", Line($"{project.Loader} {project.LoaderVersion}".Trim())),
        new Field("Path", Line(project.Root))];

    private static IComponent NextProjectCommand(PublicProject project) =>
        new Info($"Run modpack -p {project.Id} project status to inspect this project.");

    private static IEnumerable<IComponent> Projects(ProjectList projects)
    {
        yield return new Field("Root", Line(projects.Root));
        if (projects.Items.Length == 0)
        {
            yield return new Info("No registered projects. Run modpack project create --help or modpack project register --help to get started.");
            yield break;
        }
        yield return new Table(["ID", "Name", "Minecraft", "Loader"], projects.Items.Select(item =>
            new Row(item.Id, item.Name, item.Minecraft, item.Loader)));
    }

    private static IEnumerable<IComponent> Search(SearchData data)
    {
        var search = data.Search;
        yield return new Field("Query", Line(search.Query));
        yield return new Field("Compatibility", data.Project is { } project
            ? ProjectCompatibility(project) : "Any Minecraft version or loader");
        yield return new Field("Type", Line(search.Type));
        yield return new Field("Results", $"{search.Results.Length} shown of {search.TotalHits}");
        if (search.Results.Length == 0)
        {
            yield return new Info(data.Project is null ? "No matching content." : "No compatible content matched the search.");
            yield break;
        }
        foreach (var item in search.Results)
        {
            yield return new Text($"[{item.Number}] {Line(item.Name)} ({Line(item.Type)})");
            yield return new Subtext($"ID {Line(item.Id)} · slug {Line(item.Slug)} · by {Line(item.Author)} · {item.Downloads} downloads");
            if (!string.IsNullOrWhiteSpace(item.Description)) yield return new Subtext(Line(item.Description));
        }
        yield return new Info($"Run modpack -p {data.Project?.Id ?? "<project>"} content add <number> to install a result. Its ID or slug also works.");
    }

    private static IEnumerable<IComponent> Versions(VersionListData data)
    {
        var versions = data.Versions;
        yield return new Field("Item", Line(versions.ItemName));
        yield return new Field("Compatibility", ProjectCompatibility(data.Project));
        yield return new Field("Type", Line(versions.ItemType));
        yield return new Field("Compatible versions", versions.Items.Length);
        if (versions.Items.Length == 0)
        {
            yield return new Info("No compatible versions.");
            yield break;
        }
        foreach (var item in versions.Items)
        {
            var marker = item.Installed ? " (installed)" : item.Number == 1 ? " (latest)" : "";
            yield return new Text($"[{item.Number}] {Line(item.Version)}{marker}");
            yield return new Subtext(string.Join(" · ", new[] { item.VersionType, $"ID {item.Id}", item.Filename, item.Published }
                .Where(value => !string.IsNullOrWhiteSpace(value)).Select(Line)));
        }
        yield return new Info($"Run modpack -p {data.Project.Id} content update <content> --to <number> to select a version. An exact version ID also works.");
    }

    private static string ProjectCompatibility(PublicProject project) =>
        string.Join(" · ", new[] { project.Id, project.Minecraft is { Length: > 0 } ? $"Minecraft {project.Minecraft}" : null, project.Loader }
            .Where(value => !string.IsNullOrWhiteSpace(value)).Select(Line));

    private static IEnumerable<IComponent> Session(SessionEnvelope session)
    {
        if (session.Data.ActiveProject is not { } id)
            return [new Info("No active project. Use --project <id> to select one.")];
        if (session.Arguments[0].Equals("current", StringComparison.OrdinalIgnoreCase))
            return [new Field("Active project", Line(id))];
        return [
            new Success($"Selected {session.Presentation?.Name ?? id} for this invocation."),
            new Info($"For subsequent commands, use --project {id} or set MODPACKTOOLS_PROJECT in the parent shell.")];
    }

    private static IEnumerable<IComponent> Update(SelfUpdatePresentation update)
    {
        yield return new Field("Current", update.CurrentVersion);
        yield return new Field("Target", update.TargetVersion);
        yield return new Field("Install root", Line(update.Root));
        yield return new Field("Source", Line(update.Source));
        yield return update.Status switch
        {
            "updated" => new Success($"ModpackTools {update.TargetVersion} installed and verified."),
            "current" => new Success(update.Notice),
            "available" => new Info(string.IsNullOrWhiteSpace(update.Notice) ? "A verified update is available." : update.Notice),
            _ => new Warning(update.Notice)
        };
        if (update.Status == "updated" && update.Notice.Length > 0) yield return new Info(update.Notice);
        if (update.Installation is { } installation)
        {
            foreach (var diagnostic in installation.Diagnostics)
                yield return new Warning($"{diagnostic.Code} · {diagnostic.Path} · {diagnostic.Message}");
            if (installation.DiagnosticsOmitted > 0)
                yield return new Warning($"{installation.DiagnosticsOmitted} additional installation diagnostics. Inspect the recovery state.");
        }
    }

    private static IEnumerable<IComponent> Doctor(DoctorView view)
    {
        if (view.Repair is { } repair)
        {
            if (repair.PackwizInstalled)
                yield return new Success($"Installed verified Packwiz at {Line(repair.PackwizPath)}.");
            if (repair.ConfigurationUpdated)
                yield return new Success(repair.PackwizPath is null ? "Saved project root." : "Saved Packwiz configuration.");
            if (repair.Project is { } project)
            {
                if (project.Changes.IsEmpty) yield return new Info("No repairable project changes are required.");
                else
                {
                    yield return project.Applied ? new Success($"Applied {project.Changes.Length} project changes.")
                        : new Info($"{project.Changes.Length} planned project changes. No project changes applied.");
                    yield return new Table(["Change", "Path"], project.Changes.Select(item =>
                        new Row(item.Before is null ? "Add" : item.After is null ? "Remove" : "Change", item.Path)));
                }
            }
            foreach (var diagnostic in repair.Diagnostics)
            {
                yield return new Warning($"{diagnostic.Code} · {diagnostic.Path}\n{diagnostic.Message}\n{diagnostic.Details}".TrimEnd());
                if (diagnostic.RetainedEvidence) yield return new Warning($"Recovery evidence retained at {Line(diagnostic.Path)}.");
            }
        }
        foreach (var group in view.Report.Checks.GroupBy(item => item.Section))
        {
            yield return new Title(group.Key);
            foreach (var check in group)
            {
                yield return Status(check.Status, $"{check.Label}  {check.Value}");
                if (check.Detail.Length > 0) yield return new Subtext(check.Detail);
                foreach (var detail in check.Items) yield return Status(detail.Status, detail.Text);
            }
        }
        if (view.Review is { } review && view.Repair?.Project?.Applied != true)
        {
            yield return ContentViews.Plan(review.Items);
            foreach (var item in review.HealthItems) yield return Status(item.Status, item.Text);
        }
        var failures = view.Report.Failures;
        var warnings = view.Report.Warnings;
        if (failures == 0) yield return new Success("No known required issues were found.");
        else
        {
            yield return new R3Cli.Failure($"{failures} required {(failures == 1 ? "issue needs" : "issues need")} attention.");
            if (view.Repair is null) yield return new Info("Run modpack doctor --fix for repair options.");
            if (view.Report.Checks.Any(item => item.Section == "PROJECT ROOT" && item.Label == "Root"
                && item.Value is "Not configured" or "Directory does not exist"))
                yield return new Info("Choose an existing project root with modpack config set root <directory>.");
        }
        if (warnings > 0) yield return new Warning($"{warnings} optional {(warnings == 1 ? "recommendation" : "recommendations")} or incomplete verification.");
    }

    internal static IEnumerable<IComponent> Diagnostics(PublicTransactionDiagnostic[]? diagnostics) =>
        (diagnostics ?? []).Select(item => new Warning($"{item.Code} · {item.Path}\n{item.Message}"));

    internal static IComponent Status(string status, string message) => status switch
    {
        "pass" => new Success(message),
        "warn" => new Warning(message),
        "fail" => new R3Cli.Failure(message),
        _ => new Info(message)
    };

    internal static IComponent Rows(string[] headers, IEnumerable<Row> rows, string empty)
    {
        var items = rows.ToArray();
        return items.Length == 0 ? new Subtext(empty) : new Table(headers, items);
    }

    internal static string Line(string? value) => (value ?? "").ReplaceLineEndings(" ");
}
