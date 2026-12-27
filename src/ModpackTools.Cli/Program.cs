using System.Text;
using System.Text.Json;
using ModpackTools.Cli;
using ModpackTools.Cli.Presentation;
using ModpackTools.Core;
using ModpackTools.Core.Processes;

Console.OutputEncoding = new UTF8Encoding(false);
if (args is ["--tool-child"]) return await NativeToolChild.RunAsync();
NativeTool.TryEnableLinuxChildReaping();
if (args is ["--human-protocol"]) { Console.WriteLine("1"); return 0; }

// Only the user-facing launcher selects --human. The existing direct executable
// and request-file protocol are non-interactive, including with stdin attached.
bool human = args is ["--human", ..];
if (human) args = args[1..];
bool json = !human || args.Contains("--json", StringComparer.Ordinal);
HumanTerminal? terminal = null;
CommandInvocation? command = null;
NativeRequest request;
try
{
    request = args switch
    {
        ["--request-path", var file] when !human => RequestReader.Read(file),
        ["--request-path", ..] when !human => throw new ProtocolException("Use --request-path <file> without additional arguments."),
        _ => new NativeRequest(args, null, null, null)
    };
}
catch (Exception error) when (error is ProtocolException or JsonException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
{
    WriteFailure(Failure.From("Core.InvalidRequest", error.Message, "InvalidData", null));
    return 2;
}

CommandResult result;
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += Cancel;
try
{
    command = CommandInvocation.Parse(request);
    if (human && !command.Options.NoHuman)
    {
        terminal = HumanTerminal.Open(command.Options, version: command.Command == "--version" && !command.IsHelp);
        var interaction = new HumanCommand(terminal, cancellation.Token);
        result = await interaction.RunAsync(command);
    }
    else result = await CommandRouter.ExecuteAsync(command, cancellation.Token);
}
catch (OperationCanceledException)
{
    return WriteFailure(Failure.From("ModpackTools.Core.OperationCancelled",
        "Operation was cancelled. Try: retry when ready.", "OperationStopped", null));
}
catch (CommandLineException error)
{
    return WriteFailure(error.Failure);
}
catch (DomainException error)
{
    var message = Sentence(error.Message);
    if (!string.IsNullOrWhiteSpace(error.Details)) message += Environment.NewLine + "Details: " + Sentence(error.Details);
    message += Environment.NewLine + "Try: " + error.Hint;
    return WriteFailure(Failure.From(error.Id, message, error.Category, error.Target));
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or FormatException or OverflowException)
{
    return WriteFailure(Failure.From("Core.InputReadFailed", "Could not read project data. " + error.Message
        + Environment.NewLine + "Try: check the file paths, data types and access permissions", "InvalidData", null));
}
finally
{
    Console.CancelKeyPress -= Cancel;
}

// Delivery happens after execution. A broken pipe or presentation failure
// cannot turn a committed receipt into a second, contradictory JSON reply.
try
{
    if (json)
    {
        Console.OpenStandardOutput().Write(result.Json.Span);
        Console.WriteLine();
    }
    if (result.View is not null) terminal?.Show(result);
    return 0;
}
catch (Exception error) when (HumanTerminal.IsOutputFailure(error))
{
    if (terminal is not null)
        TryWriteError("The command completed but its result could not be displayed. Check the current state before retrying.");
    return 3;
}

void Cancel(object? sender, ConsoleCancelEventArgs signal)
{
    signal.Cancel = true;
    cancellation.Cancel();
}

int WriteFailure(Failure failure)
{
    if (json)
    {
        var response = FailureEnvelope.Create(command?.Name ?? "", command?.Arguments ?? [], failure);
        try { Console.WriteLine(JsonSerializer.Serialize(response, WireJsonContext.Default.FailureEnvelope)); }
        catch (IOException) { return 3; }
    }
    if (human && command?.Options.NoHuman != true)
    {
        try
        {
            var fallback = R3Cli.OutputConfiguration.Default.WithOverrides(command?.Options.Colour,
                command?.Options.Ascii ?? args.Contains("--ascii", StringComparer.Ordinal));
            (terminal ?? new HumanTerminal(fallback)).Show(failure);
        }
        catch (Exception error) when (HumanTerminal.IsOutputFailure(error)) { TryWriteError(failure.Id); }
    }
    return 1;
}

static void TryWriteError(string message)
{
    try { Console.Error.WriteLine(message); }
    catch (IOException) { }
}

static string Sentence(string text)
{
    var result = text.Trim();
    return result.EndsWith('.') || result.EndsWith('!') || result.EndsWith('?') ? result : result + ".";
}
