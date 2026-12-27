using ModpackTools.Core;
using ModpackTools.Core.Data;
using ModpackTools.Core.Diagnostics;
using R3Cli;

namespace ModpackTools.Cli.Presentation;

// Human decisions are made outside the command handlers. Each commit is bound
// to the same review token that the adapter protocol uses.
internal sealed class HumanCommand(HumanTerminal terminal, CancellationToken token)
{
    private bool _declined;

    internal async Task<CommandResult> RunAsync(CommandInvocation request)
    {
        if (request.IsHelp) return await Execute(request);
        if (request.Command == "config" && request.Operation == "init" && request.Arguments.Length == 1
            && request.Options.Project is null)
            return await ConfigurationWizard.RunAsync(terminal, token);
        CommandResult result;
        try { result = await RunConfiguredAsync(request); }
        catch (DomainException error) when (error.Id == "ModpackTools.Configuration.MissingRoot"
            && request.Command is not ("config" or "doctor") && !request.Has("--dry-run")
            && !request.Has("--yes") && HumanTerminal.Interactive)
        {
            // MissingRoot comes from preflight, before a project is opened or changed.
            if (!await terminal.ConfirmAsync("No project root is configured. Start setup?", true, token)) throw;
            terminal.Show(await ConfigurationWizard.RunAsync(terminal, token));
            result = await RunConfiguredAsync(request);
        }
        // A declined preview has already been displayed. Keep its JSON receipt.
        return _declined ? result with { View = null } : result;
    }

    private async Task<CommandResult> RunConfiguredAsync(CommandInvocation request)
    {
        if (request.Command == "doctor" && request.Has("--fix")) return await RepairAsync(request);
        if (request.Has("--dry-run") || request.Has("--check"))
            return await Execute(request);

        return (request.Command, request.Operation) switch
        {
            ("content", "remove") or ("self-update", _) => await ReviewAsync(request),
            _ => await Execute(request)
        };
    }

    private Task<CommandResult> Execute(CommandInvocation request) => terminal.ExecuteAsync(request, token);

    private async Task<CommandResult> ReviewAsync(CommandInvocation request)
    {
        // Preserve invalid duplicate switches for the ordinary syntax validator.
        if (request.Command == "self-update" && request.Arguments.Count(IsYes) > 1)
            return await Execute(request);
        var preview = await Execute(WithoutYes(request));
        if (request.Has("--yes") && preview.View?.Value is SelfUpdatePresentation { Status: "unavailable" } missing)
            throw SelfUpdateCommand.MissingAsset(missing.Notice, missing.Source);

        var review = preview.View?.Value switch
        {
            ChangesView { Transaction.ChangeCount: > 0, Removal: { } removal } => removal.ReviewToken,
            SelfUpdatePresentation { NeedsConfirmation: true } update => update.ReviewToken,
            _ => null
        };
        if (review is null) return preview;
        var prompt = request.Command == "content" ? "Remove the listed content?" : "Install the reviewed version?";
        return await ConfirmAsync(request, preview, prompt, defaultYes: false)
            ? await Execute(Approved(request, review)) : preview;
    }

    private async Task<bool> ConfirmAsync(CommandInvocation request, CommandResult preview, string prompt, bool defaultYes)
    {
        if (request.Has("--yes")) return true;
        terminal.Show(preview);
        if (HumanTerminal.Interactive && await terminal.ConfirmAsync(prompt, defaultYes, token)) return true;
        _declined = true;
        string message = request.Command == "doctor" ? "No project repairs applied." : "No changes applied.";
        if (!HumanTerminal.Interactive)
            message += " Run again with --yes to approve these changes.";
        terminal.Show([new Info(message)]);
        return false;
    }

    private async Task<CommandResult> RepairAsync(CommandInvocation request)
    {
        var dryRun = request.Has("--dry-run");
        var preview = WithoutYes(request);
        var environment = preview with { DoctorScope = DoctorRepairScope.Environment };
        var check = await Execute(environment);
        if (dryRun) terminal.Show([new Info("Dry run. No configuration or project changes will be applied.")]);
        if (check.View?.Value is DoctorView { Report.Failures: > 0 } && !dryRun &&
            (request.Has("--yes") || await terminal.ConfirmAsync("Install the verified Packwiz build?", true, token)))
        {
            check = await Execute(Approved(environment, null));
            if (check.View?.Value is DoctorView { Repair.Diagnostics.IsEmpty: false }) return check;
        }

        if (check.View?.Value is not DoctorView { Repair: { } environmentRepair } environmentView)
            throw new InvalidOperationException("The environment inspection did not return a repair plan.");
        try
        {
            if (environmentRepair.Applied)
                terminal.Show([new Success("Verified Packwiz is ready for project checks.")]);
            bool ready = environmentView.Report.Failures == 0;
            if (ready && !HasProjectRoot())
            {
                var saved = dryRun || request.Has("--yes") ? null : await OfferRootAsync(preview);
                ready = saved is not null;
                if (saved is not null)
                {
                    // This is a separate commit. Preserve it if the next check fails or is cancelled.
                    environmentRepair = environmentRepair with { ConfigurationUpdated = true };
                    terminal.Show(saved);
                }
            }
            var final = ready ? await RepairProjectAsync(request, preview, dryRun) : await ReportAsync(preview);
            if (final.View?.Value is not DoctorView report)
                throw new InvalidOperationException("Missing project report.");
            return DoctorResponse.Complete(request, report, environmentRepair);
        }
        catch (Exception error) when (environmentRepair.Applied &&
            error is DomainException or IOException or UnauthorizedAccessException or OperationCanceledException)
        {
            var failure = new DoctorRepairDiagnostic((error as DomainException)?.Id ?? "Doctor.RepairIncomplete",
                environmentRepair.PackwizPath ?? ToolPaths.ConfigurationHome, error.Message, (error as DomainException)?.Details,
                error.Data["ModpackTools.RetainStage"] is true);
            var report = new DoctorReport(environmentView.Report.Checks.Add(new("SYSTEM", "fail",
                "Project repair", failure.Code, error.Message, [])));
            return DoctorResponse.Complete(request, new(report, null, null),
                environmentRepair with { Diagnostics = [.. environmentRepair.Diagnostics, failure] });
        }
    }

    private static bool HasProjectRoot()
    {
        try { _ = ConfigurationReader.ReadRoot(ToolPaths.ConfigurationHome); return true; }
        catch (DomainException error) when (error.Id is "ModpackTools.Configuration.MissingRoot" or "ModpackTools.Configuration.RootNotFound")
        {
            return false;
        }
    }

    private async Task<CommandResult?> OfferRootAsync(CommandInvocation preview)
    {
        if (!await terminal.ConfirmAsync("Configure the modpack project root now?", true, token)) return null;
        var root = await terminal.ReadAsync("Existing project root directory", token);
        if (string.IsNullOrWhiteSpace(root)) return null;
        return await Execute(preview with { Name = "config", Arguments = ["set", "root", root],
            Options = preview.Options with { Project = null } });
    }

    private async Task<CommandResult> RepairProjectAsync(CommandInvocation request, CommandInvocation preview, bool dryRun)
    {
        if (string.IsNullOrWhiteSpace(request.ActiveProject) && request.Options.Project is null)
            return await ReportAsync(preview);

        var project = preview with { DoctorScope = DoctorRepairScope.Project };
        CommandResult plan;
        try { plan = await Execute(project); }
        catch (DomainException error) when (error.Id is "ModpackTools.Project.NotSelected" or "ModpackTools.Project.NotFound" or "ModpackTools.Project.Ambiguous")
        {
            return await ReportAsync(preview);
        }
        if (dryRun || plan.View?.Value is not DoctorView { Review: { } review, Repair.Project.Changes.IsEmpty: false }) return plan;
        return await ConfirmAsync(request, plan, "Apply the project repair?", defaultYes: true)
            ? await Execute(Approved(project, review.ReviewToken)) : plan;
    }

    private Task<CommandResult> ReportAsync(CommandInvocation request) => Execute(request with
    {
        Arguments = [.. request.Arguments.Where(arg => arg.ToLowerInvariant() is not ("--fix" or "--dry-run"))]
    });

    private static bool IsYes(string value) => value.Equals("--yes", StringComparison.OrdinalIgnoreCase);
    private static CommandInvocation WithoutYes(CommandInvocation request) =>
        request with { Arguments = [.. request.Arguments.Where(arg => !IsYes(arg))] };
    private static CommandInvocation Approved(CommandInvocation request, string? review) =>
        request with { Arguments = request.Has("--yes") ? request.Arguments : [.. request.Arguments, "--yes"], ReviewToken = review };
}
