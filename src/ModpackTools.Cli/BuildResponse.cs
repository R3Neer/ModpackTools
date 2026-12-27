using System.Text.Json;
using ModpackTools.Core;
using ModpackTools.Core.Build;
using ModpackTools.Core.Transactions;

namespace ModpackTools.Cli;

internal sealed class BuildResponse(string command, string[] arguments, string root, bool includePresentation = false) : IDisposable
{
    private NativeOutputBuffer? buffer;
    private BuildResult? prepared;
    private BuildPresentation? presentation;
    private PublicInventoryItem[] resources = [];
    public ValueTask PrepareAsync(TransactionPreview<BuildResult> preview, CancellationToken cancellation)
    {
        cancellation.ThrowIfCancellationRequested();
        prepared = preview.Result;
        if (includePresentation) presentation = BuildPresentation.From(prepared);
        if (!prepared.DryRun) resources = PublicInventoryItem.Resources(prepared.Inventory.ResourceView);
        Serialize([]);
        var reserve = includePresentation ? 8 * 1024 * 1024 : 4 * 1024 * 1024;
        if (buffer!.Length > NativeOutputBuffer.MaximumBytes - reserve)
            throw new DomainException("Core.OutputLimit", "Build output leaves no diagnostic reserve", "reduce project metadata", "LimitsExceeded");
        if (!prepared.DryRun)
            buffer.Capacity = checked((int)buffer.Length + reserve);
        return ValueTask.CompletedTask;
    }
    public CommandResult Finish(TransactionResult<BuildResult> result)
    {
        if (buffer is null || prepared is null) throw new InvalidOperationException("Build output was not prepared.");
        var diagnostics = ResponseDiagnostics.Bounded(result.Diagnostics, root);
        if (diagnostics.Length != 0) Serialize(diagnostics);
        return buffer.Finish(new BuildView(prepared, diagnostics,
            arguments.Contains("--raw-log", StringComparer.OrdinalIgnoreCase)));
    }

    private void Serialize(PublicTransactionDiagnostic[] diagnostics)
    {
        var result = prepared!;
        buffer ??= new("Build", "reduce project metadata before building");
        buffer.SetLength(0);
        using var writer = new Utf8JsonWriter(buffer, new() { MaxDepth = 256 });
        ResponseJson.BeginData(writer, command, arguments);
        ResponseJson.Health(writer, result.Health);
        if (!result.DryRun)
        {
            writer.WritePropertyName("resource_packs");
            JsonSerializer.Serialize(writer, resources, WireJsonContext.Default.PublicInventoryItemArray);
            writer.WriteStartObject("build");
            writer.WriteString("path", result.Path);
            writer.WriteNumber("size_bytes", result.Size);
            writer.WriteNumber("duration_seconds", result.Duration.TotalSeconds);
            writer.WriteBoolean("dry_run", false);
            var inventory = result.Inventory;
            writer.WriteNumber("mods", inventory.Mods.Length);
            writer.WriteNumber("client_only", inventory.Mods.Count(item => item.Side == "client"));
            writer.WriteNumber("host_only", inventory.Mods.Count(item => item.Side == "server"));
            writer.WriteNumber("both", inventory.Mods.Count(item => item.Side == "both"));
            writer.WriteNumber("resources_enabled", inventory.ResourceView.Active.Length);
            writer.WriteNumber("shaders", inventory.Shaders.Length);
            writer.WriteEndObject();
        }
        ResponseJson.Diagnostics(writer, diagnostics);
        ResponseJson.EndData(writer, presentation, WireJsonContext.Default.BuildPresentation);
    }

    public void Dispose() => buffer?.Dispose();
}
