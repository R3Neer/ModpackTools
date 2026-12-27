using System.Collections.Immutable;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ModpackTools.Core.Artifacts;
using ModpackTools.Core.Graph;
using ModpackTools.Core.Versions;

namespace ModpackTools.Cli;

// Protocol 1 has a few streamed payloads with mixed key casing, recursive
// requirements or a scalar-or-array field. Keep those rules out of the domain.
internal static class ResponseJson
{
    internal static void BeginData(Utf8JsonWriter writer, string command, string[] arguments)
    {
        writer.WriteStartObject();
        writer.WriteNumber("schema_version", 1);
        writer.WriteBoolean("ok", true);
        writer.WriteString("command", command);
        writer.WritePropertyName("arguments");
        JsonSerializer.Serialize(writer, arguments, WireJsonContext.Default.StringArray);
        writer.WriteStartObject("data");
    }

    internal static void EndData<T>(Utf8JsonWriter writer, T? presentation, JsonTypeInfo<T> type) where T : class
    {
        writer.WriteEndObject();
        if (presentation is not null)
        {
            writer.WritePropertyName("presentation");
            JsonSerializer.Serialize(writer, presentation, type);
        }
        writer.WriteEndObject();
    }

    internal static void Diagnostics(Utf8JsonWriter writer, PublicTransactionDiagnostic[] diagnostics)
    {
        if (diagnostics.Length == 0) return;
        writer.WritePropertyName("diagnostics");
        JsonSerializer.Serialize(writer, diagnostics, WireJsonContext.Default.PublicTransactionDiagnosticArray);
    }

    internal static void Health(Utf8JsonWriter writer, GraphReport report)
    {
        writer.WriteStartObject("health");
        Issues(writer, "errors", report.Errors);
        Issues(writer, "warnings", report.Warnings);
        Issues(writer, "unknown", report.Unknown);
        writer.WriteEndObject();
    }

    private static void Issues(Utf8JsonWriter writer, string name, ImmutableArray<GraphIssue> issues)
    {
        writer.WriteStartArray(name);
        foreach (var issue in issues)
        {
            writer.WriteStartObject();
            writer.WriteString("Key", issue.Key);
            writer.WriteString("Code", issue.Code);
            writer.WriteString("Owner", issue.Owner);
            writer.WriteString("OwnerName", issue.OwnerName);
            writer.WritePropertyName("Requirement");
            if (issue.Requirement is { } requirement) Requirement(writer, requirement);
            else writer.WriteStringValue(issue.WarningRequirement);
            writer.WriteString("Side", issue.Side);
            writer.WriteString("Severity", issue.Severity);
            writer.WriteString("Message", issue.Message);
            writer.WriteEndObject();
        }
        writer.WriteEndArray();
    }

    private static void Requirement(Utf8JsonWriter writer, ManifestRequirement value)
    {
        writer.WriteStartObject();
        writer.WriteString("Target", value.Target);
        writer.WritePropertyName("Range");
        writer.WriteRawValue(value.Constraint.PublicJson);
        writer.WriteString("Kind", value.Kind);
        writer.WriteString("Side", value.Side);
        writer.WriteString("Scope", value.Scope);
        writer.WriteBoolean("Maven", value.Scheme == VersionScheme.Maven);
        writer.WriteString("Source", value.Source);
        writer.WriteString("SuggestedVersionId", value.SuggestedVersionId);
        Requirements(writer, "Any", value.Any);
        Requirements(writer, "All", value.All);
        writer.WritePropertyName("Unless");
        if (value.Unless is { } unless) Requirement(writer, unless);
        else writer.WriteNullValue();
        writer.WriteEndObject();
    }

    private static void Requirements(Utf8JsonWriter writer, string name, ImmutableArray<ManifestRequirement> children)
    {
        writer.WriteStartArray(name);
        if (!children.IsDefault)
            foreach (var child in children)
                Requirement(writer, child);
        writer.WriteEndArray();
    }
}
