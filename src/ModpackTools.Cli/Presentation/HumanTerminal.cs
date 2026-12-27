using ModpackTools.Core;
using R3Cli;

namespace ModpackTools.Cli.Presentation;

// Output scopes never cross a prompt. Echoed input belongs to the terminal,
// so the next response must start with a fresh region.
internal sealed class HumanTerminal(OutputConfiguration configuration)
{
    internal static HumanTerminal Open(PresentationOptions options)
    {
        try
        {
            return new(OutputConfiguration.FromEnvironment().WithOverrides(options.Colour, options.Ascii));
        }
        catch (OutputConfigurationException error)
        {
            throw new DomainException("Presentation.InvalidConfiguration", error.Message,
                "correct the R3CLI_CONFIG file or unset the variable", "InvalidData", error.Path);
        }
    }

    internal static bool Interactive => !Console.IsInputRedirected && !Console.IsErrorRedirected
        && string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"));

    internal void Show(IEnumerable<IComponent> content)
    {
        using var output = Output.Use(StandardChannel.Stderr, configuration);
        Output.Show(content).Close();
    }

    internal void Show(CommandResult result)
    {
        if (result.View is not { } view) throw new InvalidOperationException("The command has no human result.");
        Show(HumanViews.Describe(view));
    }

    internal void Show(Failure failure)
    {
        var components = new List<IComponent> { new R3Cli.Failure(failure.Message), new Subtext(failure.Id) };
        if (failure.Target.ValueKind == System.Text.Json.JsonValueKind.String && failure.Target.GetString() is { Length: > 0 } target)
            components.Add(new Field("Target", HumanViews.Line(target)));
        Show(components);
    }

    internal async Task<string?> ReadAsync(string question, CancellationToken token)
    {
        if (!Interactive) return null;
        token.ThrowIfCancellationRequested();
        Show([new Text(question)]);
        // Console's synchronized reader can block even for ReadLineAsync. The
        // host must be able to honour Ctrl+C before a confirmation or a save.
        return (await Task.Run(Console.ReadLine, token).WaitAsync(token))?.Trim();
    }

    internal async Task<bool> ConfirmAsync(string question, bool defaultYes, CancellationToken token)
    {
        var reply = await ReadAsync(question + (defaultYes ? " [Y/n]" : " [y/N]"), token);
        return reply?.ToLowerInvariant() is "yes" or "y" || defaultYes && reply == "";
    }

    internal async Task<CommandResult> ExecuteAsync(CommandInvocation request, CancellationToken token)
    {
        if (Console.IsErrorRedirected || configuration.Motion == "never" || request.IsHelp
            || !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("CI"))
            || configuration.AutoActivityAfterMs is not (>= 0 and <= int.MaxValue))
            return await CommandRouter.ExecuteAsync(request, token);

        using var done = new CancellationTokenSource();
        var activity = ShowActivityAsync(request, (int)configuration.AutoActivityAfterMs, done.Token);
        try { return await CommandRouter.ExecuteAsync(request, token); }
        finally
        {
            done.Cancel();
            await activity;
        }
    }

    private async Task ShowActivityAsync(CommandInvocation request, int delay, CancellationToken done)
    {
        try
        {
            await Task.Delay(delay, done);
            using var output = Output.Use(StandardChannel.Stderr, configuration);
            var view = Output.Show(new ActivityDisplay($"Running modpack {HumanViews.Line(request.Name)}"));
            try { await Task.Delay(Timeout.Infinite, done); }
            finally { view.Remove(); }
        }
        catch (OperationCanceledException) when (done.IsCancellationRequested) { }
        catch (Exception error) when (IsOutputFailure(error))
        {
            // An optional indicator must never replace a command's result.
        }
    }

    internal static bool IsOutputFailure(Exception error) =>
        error is IOException or UnauthorizedAccessException or ArgumentException or InvalidOperationException or FormatException or DomainException;
}
