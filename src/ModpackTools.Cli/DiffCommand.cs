using System.Collections.Immutable;
using System.Text.Json;
using ModpackTools.Core;
using ModpackTools.Core.Build;
using ModpackTools.Core.Processes;
using ModpackTools.Core.Transactions;

namespace ModpackTools.Cli;

internal static class DiffCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var values = call.Parse().Positionals;
        if (values.Count != 0)
            throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", "modpack diff",
                targetData: values.Count == 1 ? new TextTarget(values[0]) : new TextListTarget([.. values]));
        var project = call.SelectProject();
        var state = ToolPaths.StateHome;
        using var output = new NativeOutputBuffer("Diff", "reduce the compared project");
        var result = await ProjectDiff.CompareAsync(project, configurationDirectory, state, ResolveTool, Environment.ProcessPath!,
            cancellation: cancellation, prepareOutput: Prepare).ConfigureAwait(false);
        var diagnostics = ResponseDiagnostics.Bounded(result.Diagnostics, project.Root);
        if (diagnostics.Length != 0) Serialize(result.Result, diagnostics);
        return output.Finish(new DiffView(PublicProject.From(project), result.Result, diagnostics));

        ValueTask Prepare(TransactionPreview<ProjectDiffResult> preview, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            Serialize(preview.Result, []);
            if (output.Length > 60L * 1024 * 1024)
                throw new DomainException("Core.OutputLimit", "Diff output leaves no diagnostic reserve", "reduce the compared project", "LimitsExceeded");
            return ValueTask.CompletedTask;
        }

        void Serialize(ProjectDiffResult result, PublicTransactionDiagnostic[] diagnostics)
        {
            var comparison = result.Comparison;
            output.SetLength(0);
            using var writer = new Utf8JsonWriter(output);
            ResponseJson.BeginData(writer, call.Name, call.Arguments);
            writer.WriteStartObject("diff");
            writer.WriteNumber("total", comparison.Total);
            Rows(writer, "added", comparison.Added, static item => (item.Kind, item.Path));
            Rows(writer, "changed", comparison.Changed, static item => (item.Kind, item.Path));
            Rows(writer, "removed", comparison.Removed, static item => (item.Kind, item.Path));
            writer.WriteEndObject();
            ResponseJson.Diagnostics(writer, diagnostics);
            var presentation = call.IncludePresentation ? new DiffPresentation("diff", PublicProject.From(project),
                Path.GetFileName(result.BaselinePath), result.BaselineUtc) : null;
            ResponseJson.EndData(writer, presentation, WireJsonContext.Default.DiffPresentation);
        }

        PackwizObservation ResolveTool() => PackwizRefresh.ResolveForConfiguration(configurationDirectory);
    }

    private static void Rows<T>(Utf8JsonWriter writer, string name, ImmutableArray<T> items,
        Func<T, (string Kind, string Path)> fields)
    {
        // Preserve protocol 1's scalar shape for an empty or single-item result.
        writer.WritePropertyName(name);
        if (items.IsEmpty) Row(null, null);
        if (items.Length > 1) writer.WriteStartArray();
        foreach (var item in items)
        {
            var (kind, path) = fields(item);
            Row(kind, path);
        }
        if (items.Length > 1) writer.WriteEndArray();

        void Row(string? kind, string? path)
        {
            writer.WriteStartObject();
            writer.WriteString("kind", kind);
            writer.WriteString("path", path);
            writer.WriteEndObject();
        }
    }
}
