using System.Diagnostics;
using ModpackTools.Core;
using ModpackTools.Core.Build;
using ModpackTools.Core.Data;
using ModpackTools.Core.Processes;
using ModpackTools.Core.Projects;
using ModpackTools.Core.Transactions;

namespace ModpackTools.Cli;

internal static class BuildCommand
{
    internal static async Task<CommandResult> RunAsync(CommandContext call, CancellationToken cancellation)
    {
        var configurationDirectory = call.ConfigurationDirectory;
        var (values, switches) = call.Parse();
        if (values.Count != 0)
        {
            call.RejectBareOptions(values, "no-refresh", "keep-old", "open", "raw-log");
            throw new DomainException("Command.InvalidArguments", "The command arguments do not match the expected syntax", "modpack build [options]",
                targetData: values.Count == 1 ? new TextTarget(values[0]) : new TextListTarget([.. values]));
        }
        var project = call.SelectProject();
        var state = ToolPaths.StateHome;
        var dryRun = switches.ContainsKey("dry-run"); using var output = new BuildResponse(call.Name, call.Arguments, project.Root, call.IncludePresentation);
        var result = await BuildOperation.ExecuteAsync(project, new(switches.ContainsKey("no-refresh"), switches.ContainsKey("keep-old"), switches.ContainsKey("raw-log"), switches.ContainsKey("strict"), dryRun),
            configurationDirectory, state, DateTimeOffset.UtcNow, ResolveTool, Environment.ProcessPath!, cancellation: cancellation, prepareOutput: output.PrepareAsync).ConfigureAwait(false);
        if (switches.ContainsKey("open") && !dryRun)
        {
            try { using var process = WindowsProcess.StartNew(RevealArchive(result.Result.Path)); }
            catch (Exception error) when (error is System.ComponentModel.Win32Exception or IOException or InvalidOperationException or DomainException)
            {
                result = result with
                {
                    Diagnostics = result.Diagnostics.Add(new TransactionDiagnostic("Build.OpenFailed", result.Result.Path,
                error is DomainException domain ? domain.Id + ": " + domain.Message + "; " + domain.Details : error.Message))
                };
            }
        }
        return output.Finish(result);
        PackwizObservation ResolveTool() => PackwizRefresh.ResolveForConfiguration(configurationDirectory);
    }

    private static ProcessStartInfo RevealArchive(string path)
    {
        if (OperatingSystem.IsWindows())
            return new(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"))
            { UseShellExecute = false, ArgumentList = { "/select," + path } };
        if (OperatingSystem.IsMacOS())
            return new("/usr/bin/open") { UseShellExecute = false, ArgumentList = { "-R", path } };
        return new("/usr/bin/xdg-open") { UseShellExecute = false, ArgumentList = { Path.GetDirectoryName(path)! } };
    }
}
