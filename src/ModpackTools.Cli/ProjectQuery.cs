using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Inventory;
using ModpackTools.Core.Projects;

namespace ModpackTools.Cli;

internal static class ProjectQuery
{
    internal static CommandResult Run(CommandInvocation request, string directory, CancellationToken token)
    {
        var name = request.Name;
        var args = request.Arguments;
        var operation = request.Operation!;
        bool category = request.Command == "category";
        bool selected = category || operation == "status";
        bool select = operation == "use";
        var syntax = $"modpack {request.Command} {operation}" + (select ? " <id>" : "");
        if (!selected && request.Options.Project is { } forbidden)
            throw new DomainException("Option.ForbiddenCombination", "Option '--project' is not valid for this operation", syntax, target: forbidden);
        if (selected)
            foreach (var argument in args.Skip(1))
                if (argument.StartsWith("--", StringComparison.Ordinal))
                {
                    var option = argument[2..].Split('=', 2)[0];
                    throw new DomainException("Option.Unknown", $"Option '--{option}' is not recognized for this command", "run the command with --help", target: option);
                }
        if (args.Length != (select ? 2 : 1))
            throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", syntax,
                targetData: args.Length == 1 ? null : args.Length == 2 ? new TextTarget(args[1]) : new TextListTarget(args[1..]));

        if (operation == "current")
            return Session(request.ActiveProject, null);
        if (select && args[1].Length == 0)
            throw new DomainException("Project.InvalidSelection", "The project ID cannot be empty", syntax, target: "");

        if (!category && operation == "list")
        {
            var catalogue = ProjectReader.Discover(ConfigurationReader.ReadRoot(directory));
            var projects = new ProjectList(catalogue.Root, catalogue.Projects.Select(PublicProject.From).ToArray());
            return CommandResult.Encode(new ProjectListEnvelope(1, true, name, args, new(projects)),
                WireJsonContext.Default.ProjectListEnvelope, projects, "Project list");
        }

        string id = ProjectSelection.EffectiveId(select ? args[1] : request.Options.Project, request.ActiveProject);
        var project = ProjectSelection.Find(ProjectReader.Discover(ConfigurationReader.ReadRoot(directory)), id);
        if (select)
            return Session(project.Id, request.Options.NoHuman ? null : new("session", project.Name));

        if (category)
        {
            var view = CategoryList.Read(project);
            token.ThrowIfCancellationRequested();
            CategoryReferenceCache.Write(directory, view, DateTimeOffset.UtcNow);
            var categories = new CategoryListData(PublicCategories.From(view));
            return CommandResult.Encode(new CategoryListEnvelope(1, true, name, args, categories),
                WireJsonContext.Default.CategoryListEnvelope, categories, "Category list");
        }

        ProjectStructure.Assert(project);
        var inventory = InventoryReader.Read(project);
        token.ThrowIfCancellationRequested();
        var status = new ProjectStatusData(PublicProject.From(project), new(inventory.Mods.Length,
            inventory.ResourceView.Active.Length, inventory.ResourceView.Inactive.Length, inventory.Shaders.Length));
        return CommandResult.Encode(new ProjectStatusEnvelope(1, true, name, args, status),
            WireJsonContext.Default.ProjectStatusEnvelope, status, "Project status");

        CommandResult Session(string? activeProject, SessionPresentation? presentation)
        {
            var result = new SessionEnvelope(1, true, name, args, new(activeProject), presentation);
            return CommandResult.Encode(result, WireJsonContext.Default.SessionEnvelope, result, "Project selection");
        }
    }
}
