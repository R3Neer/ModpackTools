using ModpackTools.Core;
using ModpackTools.Core.Diagnostics;
using ModpackTools.Core.Data;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Processes;

namespace ModpackTools.Cli;

internal static class DoctorCommand
{
    public static async Task<CommandResult> RunAsync(string command, string[] arguments, string? requestedProject, string? activeProject,
        string configurationDirectory, CancellationToken cancellation, DoctorRepairScope scope = DoctorRepairScope.All,
        bool includePresentation = false, string? reviewToken = null)
    {
        var switches = new HashSet<string>(StringComparer.OrdinalIgnoreCase); var values = new List<string>();
        foreach (var token in arguments)
        {
            if (!token.StartsWith("--", StringComparison.Ordinal)) { values.Add(token); continue; }
            var parts = token[2..].Split('=', 2); var name = parts[0];
            if (!new[] { "fix", "yes", "dry-run", "strict", "allow-downgrade", "details" }.Contains(name, StringComparer.OrdinalIgnoreCase))
                throw new DomainException("Option.Unknown", $"Option '--{name}' is not recognized for this command", "run the command with --help", target: name);
            if (parts.Length != 1) throw new DomainException("Option.UnexpectedValue", $"Option '--{name}' does not accept a value", $"--{name}", target: name);
            switches.Add(name);
        }
        if (values.Count != 0) throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", "modpack doctor [--fix] [--yes]",
            targetData: values.Count == 1 ? new TextTarget(values[0]) : new TextListTarget([.. values]));
        if (switches.Contains("yes") && !switches.Contains("fix")) throw new DomainException("Option.RequiredCombination", "Option '--yes' requires '--fix'", "modpack doctor --fix --yes");
        var state = ToolPaths.StateHome;
        var observedConfiguration = scope == DoctorRepairScope.Project ? ConfigurationStore.Observe(configurationDirectory) : null;
        DoctorProjectReviewPresentation? presentation = null;
        var report = await ReadReportAsync();
        var originalReport = report;
        using var output = new NativeOutputBuffer("Doctor", "reduce diagnostic detail before retrying");
        Serialize(report, null);
        if (switches.Contains("fix") && switches.Contains("yes") && !switches.Contains("dry-run"))
        {
            CheckReserve(); output.Capacity = 64 * 1024 * 1024;
        }
        DoctorRepairResult? repair = null;
        if (switches.Contains("fix"))
        {
            ProjectContext? project = null;
            if (scope != DoctorRepairScope.Environment && (!string.IsNullOrWhiteSpace(requestedProject) || !string.IsNullOrWhiteSpace(activeProject)))
            {
                try { project = ProjectSelection.Find(ProjectReader.Discover(ConfigurationReader.ReadRoot(configurationDirectory), new(100000, 10000), cancellation), ProjectSelection.EffectiveId(requestedProject, activeProject)); }
                catch (DomainException) when (scope != DoctorRepairScope.Project) { /* The default report retains the selection/root failure. */ }
            }
            repair = await DoctorRepair.ExecuteAsync(configurationDirectory, state, Path.GetTempPath(),
                Environment.ProcessPath!, project, new(switches.Contains("yes"), switches.Contains("dry-run"), switches.Contains("strict"), switches.Contains("allow-downgrade"), scope),
                DateTimeOffset.UtcNow, cancellation, (receipt, token) =>
                {
                    token.ThrowIfCancellationRequested(); Serialize(originalReport, receipt); CheckReserve(); return ValueTask.CompletedTask;
                }, reviewProject: scope == DoctorRepairScope.Project ? ReviewProject : null).ConfigureAwait(false);
            if (repair.Applied && !repair.Diagnostics.Any(value => value.RetainedEvidence))
            {
                try
                {
                    report = await ReadReportAsync();
                }
                catch (Exception error) when (error is DomainException or IOException or UnauthorizedAccessException or OperationCanceledException)
                { report = report with { Checks = report.Checks.Add(new("SYSTEM", "fail", "Repair readback", "Could not refresh diagnostics after application", error.Message, [])) }; }
            }
            foreach (var diagnostic in repair.Diagnostics)
                report = report with { Checks = report.Checks.Add(new("SYSTEM", "fail", "Repair", diagnostic.Code, diagnostic.Path, [])) };
        }
        try { Serialize(report, repair); }
        catch (DomainException error) when (repair?.Applied == true && error.Id == "ModpackTools.Core.OutputLimit")
        {
            // The prepublication encoding of this baseline and receipt already
            // fitted with reserved space. A larger readback cannot erase success.
            report = originalReport with { Checks = originalReport.Checks.Add(new("SYSTEM", "fail", "Repair readback", "Updated diagnostics exceeded the output quota", "Pre-repair diagnostics follow; the repair receipt records actual publication.", [])) };
            Serialize(report, repair);
        }
        if (repair?.Applied != true) cancellation.ThrowIfCancellationRequested();
        return output.Finish(new DoctorView(report, repair, presentation));

        ValueTask ReviewProject(DoctorRepairResult receipt, PackwizObservation tool, CancellationToken token)
        {
            token.ThrowIfCancellationRequested();
            if (ConfigurationStore.Observe(configurationDirectory) != observedConfiguration)
                throw new DomainException("Transaction.ReviewChanged", "Configuration changed during project repair review; no reviewed project changes were applied",
                    "review the configuration and run doctor --fix again", "ResourceBusy");
            var current = DoctorProjectReviewPresentation.From(receipt, observedConfiguration!, tool,
                switches.Contains("strict"), switches.Contains("allow-downgrade"));
            current.AssertReviewed(reviewToken);
            presentation = current;
            return ValueTask.CompletedTask;
        }
        async Task<DoctorReport> ReadReportAsync()
        {
            if (scope != DoctorRepairScope.Environment)
                return await Doctor.ReadAsync(configurationDirectory, state, AppContext.BaseDirectory, requestedProject, activeProject,
                    DateTimeOffset.UtcNow, Environment.ProcessPath!, switches.Contains("details"), cancellation: cancellation).ConfigureAwait(false);

            var tool = PackwizRefresh.ResolveForConfiguration(configurationDirectory);
            return new([new("PACKWIZ", tool.Available ? "pass" : "fail", "Executable", tool.Available ? "Available" : "Not found", tool.Path ?? "", [])]);
        }

        void CheckReserve()
        {
            if (output.Length > 48L * 1024 * 1024) throw new DomainException("Core.OutputLimit", "Doctor repair output leaves insufficient diagnostic reserve", "reduce diagnostic detail before applying repair", "LimitsExceeded");
        }
        void Serialize(DoctorReport report, DoctorRepairResult? repair) =>
            DoctorResponse.Write(output, command, arguments, report, repair, includePresentation ? presentation : null);
    }
}
