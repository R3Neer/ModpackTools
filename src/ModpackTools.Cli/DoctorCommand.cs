using ModpackTools.Core;
using ModpackTools.Core.Diagnostics;
using ModpackTools.Core.Data;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Processes;

namespace ModpackTools.Cli;

internal static class DoctorCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var scope = call.Request.DoctorScope ?? DoctorRepairScope.All;
        var (values, switches) = call.Parse();
        if (values.Count != 0) throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", "modpack doctor [--fix] [--yes]",
            targetData: values.Count == 1 ? new TextTarget(values[0]) : new TextListTarget([.. values]));
        if (switches.ContainsKey("yes") && !switches.ContainsKey("fix")) throw new DomainException("Option.RequiredCombination", "Option '--yes' requires '--fix'", "modpack doctor --fix --yes");
        var state = ToolPaths.StateHome;
        var observedConfiguration = scope == DoctorRepairScope.Project ? ConfigurationStore.Observe(configurationDirectory) : null;
        DoctorProjectReviewPresentation? presentation = null;
        var report = await ReadReportAsync();
        var originalReport = report;
        using var output = new NativeOutputBuffer("Doctor", "reduce diagnostic detail before retrying");
        Serialize(report, null);
        if (switches.ContainsKey("fix") && call.Request.Approved && !switches.ContainsKey("dry-run"))
            CheckReserve();
        DoctorRepairResult? repair = null;
        if (switches.ContainsKey("fix"))
        {
            ProjectContext? project = null;
            if (scope != DoctorRepairScope.Environment && (!string.IsNullOrWhiteSpace(call.Request.Options.Project) || !string.IsNullOrWhiteSpace(call.Request.ActiveProject)))
            {
                try { project = ProjectSelection.Find(ProjectReader.Discover(ConfigurationReader.ReadRoot(configurationDirectory), new(100000, 10000), cancellation), ProjectSelection.EffectiveId(call.Request.Options.Project, call.Request.ActiveProject)); }
                catch (DomainException) when (scope != DoctorRepairScope.Project) { /* The default report retains the selection/root failure. */ }
            }
            repair = await DoctorRepair.ExecuteAsync(configurationDirectory, state, Path.GetTempPath(),
                Environment.ProcessPath!, project, new(call.Request.Approved, switches.ContainsKey("dry-run"), switches.ContainsKey("strict"), switches.ContainsKey("allow-downgrade"), scope),
                DateTimeOffset.UtcNow, cancellation, (receipt, token) =>
                {
                    token.ThrowIfCancellationRequested();
                    Serialize(originalReport, receipt);
                    CheckReserve();
                    // This callback runs before each actual write. A healthy environment
                    // never needs to hold the full post-commit diagnostic allowance.
                    output.Capacity = NativeOutputBuffer.MaximumBytes;
                    return ValueTask.CompletedTask;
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
                switches.ContainsKey("strict"), switches.ContainsKey("allow-downgrade"));
            current.AssertReviewed(call.Request.ReviewToken);
            presentation = current;
            return ValueTask.CompletedTask;
        }
        async Task<DoctorReport> ReadReportAsync()
        {
            if (scope != DoctorRepairScope.Environment)
                return await Doctor.ReadAsync(configurationDirectory, state, AppContext.BaseDirectory, call.Request.Options.Project, call.Request.ActiveProject,
                    DateTimeOffset.UtcNow, Environment.ProcessPath!, switches.ContainsKey("details"), cancellation: cancellation).ConfigureAwait(false);

            var tool = PackwizRefresh.ResolveForConfiguration(configurationDirectory);
            return new([new("PACKWIZ", tool.Available ? "pass" : "fail", "Executable", tool.Available ? "Available" : "Not found", tool.Path ?? "", [])]);
        }

        void CheckReserve()
        {
            if (output.Length > 48L * 1024 * 1024) throw new DomainException("Core.OutputLimit", "Doctor repair output leaves insufficient diagnostic reserve", "reduce diagnostic detail before applying repair", "LimitsExceeded");
        }
        void Serialize(DoctorReport report, DoctorRepairResult? repair) =>
            DoctorResponse.Write(output, call.Name, call.Arguments, report, repair, call.IncludePresentation ? presentation : null);
    }
}
