using System.Text.Json;
using ModpackTools.Core;
using ModpackTools.Core.Diagnostics;

namespace ModpackTools.Cli;

internal static class DoctorResponse
{
    // A human repair can span two independent approvals. Return one receipt
    // including work that already succeeded before the project was reviewed.
    internal static CommandResult Complete(CommandInvocation request, DoctorView current, DoctorRepairResult environment)
    {
        var repair = current.Repair is null ? environment : current.Repair with
        {
            PackwizInstalled = environment.PackwizInstalled,
            PackwizPath = environment.PackwizPath,
            ConfigurationUpdated = environment.ConfigurationUpdated,
            Diagnostics = environment.Diagnostics.AddRange(current.Repair.Diagnostics)
        };
        var combined = current with { Repair = repair };
        using var output = new NativeOutputBuffer("Doctor", "reduce diagnostic detail before retrying");
        try { Write(output, request.Name, request.Arguments, combined.Report, repair, combined.Review); }
        catch (DomainException error) when (repair.Applied && error.Id == "ModpackTools.Core.OutputLimit")
        {
            combined = combined with { Report = new([new("SYSTEM", "fail", "Repair readback",
                "Full report exceeds the output limit", "Run doctor again to inspect the installed state.", [])]), Review = null };
            Write(output, request.Name, request.Arguments, combined.Report, repair, null);
        }
        return output.Finish(combined);
    }

    internal static void Write(NativeOutputBuffer output, string command, string[] arguments, DoctorReport report,
        DoctorRepairResult? repair, DoctorProjectReviewPresentation? presentation)
    {
        bool approved = arguments.Contains("--yes", StringComparer.OrdinalIgnoreCase);
        bool dryRun = arguments.Contains("--dry-run", StringComparer.OrdinalIgnoreCase);
        output.SetLength(0); output.Position = 0;
        using (var writer = new Utf8JsonWriter(output))
        {
            writer.WriteStartObject(); writer.WriteNumber("schema_version", 1); writer.WriteBoolean("ok", true); writer.WriteString("command", command);
            writer.WriteStartArray("arguments"); foreach (var argument in arguments) writer.WriteStringValue(argument); writer.WriteEndArray();
            writer.WriteStartObject("data"); writer.WriteStartObject("doctor"); writer.WriteNumber("failures", report.Failures); writer.WriteNumber("warnings", report.Warnings);
            writer.WriteStartArray("checks");
            foreach (var check in report.Checks)
            {
                writer.WriteStartObject(); writer.WriteString("section", check.Section); writer.WriteString("status", check.Status); writer.WriteString("label", check.Label);
                writer.WriteString("value", check.Value); writer.WriteString("detail", check.Detail); writer.WriteStartArray("items");
                foreach (var item in check.Items) { writer.WriteStartObject(); writer.WriteString("Status", item.Status); writer.WriteString("Text", item.Text); writer.WriteEndObject(); }
                writer.WriteEndArray(); writer.WriteEndObject();
            }
            writer.WriteEndArray();
            if (repair is not null)
            {
                writer.WriteStartObject("repair"); writer.WriteBoolean("applied", repair.Applied); writer.WriteBoolean("dry_run", dryRun);
                writer.WriteBoolean("preview", !repair.Applied && !approved && !dryRun);
                writer.WriteBoolean("packwiz_installed", repair.PackwizInstalled); writer.WriteString("packwiz_path", repair.PackwizPath);
                writer.WriteBoolean("configuration_updated", repair.ConfigurationUpdated);
                writer.WriteBoolean("project_applied", repair.Project?.Applied == true);
                writer.WriteNumber("change_count", repair.Project?.Changes.Length ?? 0); writer.WriteStartArray("changes");
                if (repair.Project is not null) foreach (var change in repair.Project.Changes)
                { writer.WriteStartObject(); writer.WriteString("kind", change.Before is null ? "add" : change.After is null ? "remove" : "change"); writer.WriteString("path", change.Path); writer.WriteEndObject(); }
                writer.WriteEndArray();
                writer.WriteNumber("diagnostics_omitted", Math.Max(0, repair.Diagnostics.Length - 15));
                writer.WriteStartArray("diagnostics");
                foreach (var diagnostic in repair.Diagnostics.OrderByDescending(value => value.RetainedEvidence).Take(15))
                {
                    writer.WriteStartObject(); writer.WriteString("code", diagnostic.Code); writer.WriteString("path", diagnostic.Path);
                    writer.WriteString("message", diagnostic.Message[..Math.Min(2048, diagnostic.Message.Length)]);
                    writer.WriteString("details", diagnostic.Details is null ? null : diagnostic.Details[..Math.Min(65536, diagnostic.Details.Length)]);
                    writer.WriteBoolean("retained_evidence", diagnostic.RetainedEvidence);
                    writer.WriteBoolean("truncated", diagnostic.Message.Length > 2048 || diagnostic.Details?.Length > 65536);
                    writer.WriteEndObject();
                }
                writer.WriteEndArray(); writer.WriteEndObject();
            }
            writer.WriteEndObject(); writer.WriteEndObject();
            if (presentation is not null)
            {
                writer.WritePropertyName("presentation");
                JsonSerializer.Serialize(writer, presentation, WireJsonContext.Default.DoctorProjectReviewPresentation);
            }
            writer.WriteEndObject();
        }
    }
}
