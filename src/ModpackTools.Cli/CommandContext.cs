using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Projects;

namespace ModpackTools.Cli;

// Adapter context only. Core operations accept typed requests and never see argv.
internal sealed class CommandContext(CommandInvocation request, CommandRoute route)
{
    internal CommandInvocation Request => request;
    internal string Name => request.Name;
    internal string[] Arguments => request.Arguments;
    internal bool IncludePresentation => !request.Options.NoHuman;
    internal string ConfigurationDirectory { get; } = ToolPaths.ConfigurationHome;

    internal CommandArguments Parse() => CommandArguments.Parse(route, Arguments);

    internal ProjectContext SelectProject()
    {
        var id = ProjectSelection.EffectiveId(request.Options.Project, request.ActiveProject);
        var catalogue = ProjectReader.Discover(ConfigurationReader.ReadRoot(ConfigurationDirectory));
        return ProjectSelection.Find(catalogue, id);
    }

    internal void RejectBareOptions(List<string> values, params ReadOnlySpan<string> names)
    {
        foreach (var value in values)
        {
            bool known = names.IsEmpty
                ? CommandArguments.HasOption(route.Values, value) || CommandArguments.HasOption(route.Flags, value)
                : names.Contains(value, StringComparer.OrdinalIgnoreCase);
            if (known)
                throw new DomainException("Option.MissingPrefix", $"Option '{value}' must start with '--'", $"--{value}", target: value);
        }
    }
}
