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
        ProjectList projects => [
            new Field("Root", Line(projects.Root)),
            Rows(["ID", "Name", "Minecraft", "Loader"], projects.Items.Select(item =>
                new Row(item.Id, item.Name, item.Minecraft, item.Loader)), "No registered projects.")],
        SessionEnvelope session => Session(session),
        ProjectStatusData status => [
            .. Project(status.Project),
            new Field("Mods", status.Summary.Mods),
            new Field("Resource packs", $"{status.Summary.ResourcesEnabled} active, {status.Summary.ResourcesDisabled} inactive"),
            new Field("Shaders", status.Summary.Shaders)],
        ProjectCreationPresentation created => [
            new Success($"Created project {created.Project.Id}."), .. Project(created.Project),
            .. Diagnostics(created.Diagnostics)],
        ProjectRegistrationPresentation registered => [
            new Success($"Registered project {registered.Project.Id}."), .. Project(registered.Project),
            .. registered.CreatedFiles.Select(path => new Field("Created", Line(path))), .. Diagnostics(registered.Diagnostics)],
        CategoryListData data => [
            new Title(Line(data.Categories.Project.Id)),
            Rows(["#", "ID", "Category", "Mods"], data.Categories.Items.Select(item =>
                new Row(item.Number, item.Id, item.Name, item.ModCount)), "No categories."),
            .. Diagnostics(data.Diagnostics)],
        PublicSearch search => [
            new Field("Search", Line(search.Query)), new Field("Matches", search.TotalHits),
            Rows(["#", "Name", "Slug", "Author", "Downloads"], search.Results.Select(item =>
                new Row(item.Number, item.Name, item.Slug, item.Author, item.Downloads)), "No matching content.")],
        PublicVersionList versions => [
            new Title(Line(versions.ItemName)),
            Rows(["#", "Version", "Channel", "Published", "Installed"], versions.Items.Select(item =>
                new Row(item.Number, item.Version, item.VersionType, item.Published, item.Installed ? "yes" : "")),
                "No compatible versions.")],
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

    private static IEnumerable<IComponent> Project(PublicProject project) => [
        new Title(Line(project.Name ?? project.Id)),
        new Field("ID", project.Id), new Field("Version", Line(project.Version)),
        new Field("Minecraft", Line(project.Minecraft)),
        new Field("Loader", Line($"{project.Loader} {project.LoaderVersion}".Trim())),
        new Field("Path", Line(project.Root))];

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
            "updated" or "current" => new Success(update.Notice),
            "available" => new Info(string.IsNullOrWhiteSpace(update.Notice) ? "A verified update is available." : update.Notice),
            _ => new Warning(update.Notice)
        };
        if (update.Installation is { } installation)
            foreach (var diagnostic in installation.Diagnostics)
                yield return new Warning($"{diagnostic.Code} · {diagnostic.Path} · {diagnostic.Message}");
    }

    private static IEnumerable<IComponent> Doctor(DoctorView view)
    {
        if (view.Repair is { } repair)
        {
            if (repair.PackwizInstalled) yield return new Success("Installed verified Packwiz.");
            if (repair.ConfigurationUpdated) yield return new Success("Saved Packwiz configuration.");
            if (repair.Project?.Applied == true) yield return new Success("Project repair applied.");
            foreach (var diagnostic in repair.Diagnostics)
                yield return new Warning($"{diagnostic.Code} · {diagnostic.Path}\n{diagnostic.Message}\n{diagnostic.Details}".TrimEnd());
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
        if (view.Review is { } review)
        {
            yield return ContentViews.Plan(review.Items);
            foreach (var item in review.HealthItems) yield return Status(item.Status, item.Text);
        }
        yield return new Text($"{view.Report.Failures} failures, {view.Report.Warnings} warnings");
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
