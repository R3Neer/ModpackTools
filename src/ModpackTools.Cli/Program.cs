using System.Text;
using System.Text.Json;
using ModpackTools.Cli;
using ModpackTools.Core;
using ModpackTools.Core.Processes;

Console.OutputEncoding = new UTF8Encoding(false);
if (args is ["--tool-child"]) return await NativeToolChild.RunAsync();

NativeRequest request;
try
{
    request = args switch
    {
        ["--request-path", var file] => RequestReader.Read(file),
        ["--request-path", ..] => throw new ProtocolException("Use --request-path <file> without additional arguments."),
        _ => new NativeRequest(args, null, null, null)
    };
}
catch (Exception error) when (error is ProtocolException or JsonException or IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
{
    WriteFailure(null, Failure.From("Core.InvalidRequest", error.Message, "InvalidData", null));
    return 2;
}

CommandInvocation? command = null;
using var cancellation = new CancellationTokenSource();
Console.CancelKeyPress += Cancel;
try
{
    command = CommandInvocation.Parse(request);
    var result = await CommandRouter.ExecuteAsync(command, cancellation.Token);
    Console.OpenStandardOutput().Write(result.Json.Span);
    Console.WriteLine();
    return 0;
}
catch (OperationCanceledException)
{
    WriteFailure(command, Failure.From("ModpackTools.Core.OperationCancelled",
        "Operation was cancelled. Try: retry when ready.", "OperationStopped", null));
}
catch (CommandLineException error)
{
    WriteFailure(command, error.Failure);
}
catch (DomainException error)
{
    var message = Sentence(error.Message);
    if (!string.IsNullOrWhiteSpace(error.Details)) message += Environment.NewLine + "Details: " + Sentence(error.Details);
    message += Environment.NewLine + "Try: " + error.Hint;
    WriteFailure(command, Failure.From(error.Id, message, error.Category, error.Target));
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or ArgumentException or FormatException or OverflowException)
{
    WriteFailure(command, Failure.From("Core.InputReadFailed", "Could not read project data. " + error.Message
        + Environment.NewLine + "Try: check the file paths, data types and access permissions", "InvalidData", null));
}
finally
{
    Console.CancelKeyPress -= Cancel;
}
return 1;

void Cancel(object? sender, ConsoleCancelEventArgs signal)
{
    signal.Cancel = true;
    cancellation.Cancel();
}

static void WriteFailure(CommandInvocation? request, Failure failure)
{
    var response = FailureEnvelope.Create(request?.Name ?? "", request?.Arguments ?? [], failure);
    Console.WriteLine(JsonSerializer.Serialize(response, WireJsonContext.Default.FailureEnvelope));
}

static string Sentence(string text)
{
    var result = text.Trim();
    return result.EndsWith('.') || result.EndsWith('!') || result.EndsWith('?') ? result : result + ".";
}
