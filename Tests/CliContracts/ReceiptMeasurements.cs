using System.Runtime.InteropServices;
using System.Text.Json;
using ModpackTools.Cli;
using ModpackTools.Core.Diagnostics;
using ModpackTools.Core.Processes;
using ModpackTools.Core.Transactions;

// Isolate the persistent allocation from process startup, the terminal and project I/O.
internal static class ReceiptMeasurements
{
    internal static async Task RunAsync(bool verify)
    {
        if (!verify) Console.WriteLine("case,sample,json_bytes,backing_bytes,allocated_bytes");
        var home = Directory.CreateTempSubdirectory("receipt-");
        try
        {
            var config = Path.Combine(home.FullName, "config");
            Environment.SetEnvironmentVariable("MODPACKTOOLS_CONFIG_HOME", config);
            Environment.SetEnvironmentVariable("MODPACKTOOLS_STATE_HOME", Path.Combine(home.FullName, "state"));
            // Environment-only inspection checks availability without executing a tool.
            await InvokeAsync(["config", "set", "packwiz", Environment.ProcessPath!]);
            if (!PackwizRefresh.ResolveForConfiguration(config).Available)
                throw new InvalidOperationException("The no-op environment fixture requires a local executable.");
            await Inspect("doctor-ready", () => InvokeAsync(["doctor", "--fix", "--yes"], DoctorRepairScope.Environment));
            await Inspect("preview", () => EncodeAsync(preview: true));
            await Inspect("dry-run", () => EncodeAsync(dryRun: true));
            await Inspect("unchanged", () => EncodeAsync(empty: true));
            await Inspect("commit", () => EncodeAsync());
            if (verify) Console.WriteLine("Receipt reserve contracts passed.");
        }
        finally
        {
            home.Delete(recursive: true);
        }

        async Task Inspect(string label, Func<Task<CommandResult>> operation)
        {
            if (!verify)
            {
                await MeasureAsync(label, operation);
                return;
            }
            var result = await operation();
            if (!MemoryMarshal.TryGetArray(result.Json, out var storage))
                throw new InvalidOperationException("The response storage is unavailable.");
            // Check the reserve policy, not the GC's collection schedule or host latency.
            int unused = storage.Array!.Length - result.Json.Length;
            if (label == "commit" ? unused < 4 * 1024 * 1024 : unused >= 1024 * 1024)
                throw new InvalidOperationException($"Unexpected reserve for {label} ({unused} bytes).");
        }
    }

    private static Task<CommandResult> InvokeAsync(string[] args, DoctorRepairScope? scope = null) =>
        CommandRouter.ExecuteAsync(CommandInvocation.Parse(new(args, new(null), null, scope)), default);

    private static async Task<CommandResult> EncodeAsync(bool dryRun = false, bool preview = false, bool empty = false)
    {
        var expectation = new TransactionExpectation(new("project", "id"), "snapshot",
            empty ? [] : [new("example.txt", "before", "after")]);
        var stage = new TransactionPreview<int>(1, expectation.Changes, expectation);
        using var buffer = new TransactionResponse("content", ["remove", "example"], dryRun, "project", preview);
        await buffer.PrepareAsync(stage, default);
        return buffer.Finish(new TransactionResult<int>(1, stage.Changes, !dryRun && !preview && !empty, expectation, []));
    }

    private static async Task MeasureAsync(string label, Func<Task<CommandResult>> operation)
    {
        ReadOnlyMemory<byte> reference = default;
        for (int i = -2; i < 10; i++)
        {
            long start = GC.GetTotalAllocatedBytes(precise: true);
            var result = await operation();
            long allocated = GC.GetTotalAllocatedBytes(precise: true) - start;
            if (i == -2) reference = result.Json.ToArray();
            if (!reference.Span.SequenceEqual(result.Json.Span) || !MemoryMarshal.TryGetArray(result.Json, out var storage))
                throw new InvalidOperationException("The result changed between samples.");
            using var document = JsonDocument.Parse(result.Json);
            if (!document.RootElement.GetProperty("ok").GetBoolean())
                throw new InvalidOperationException("The measured receipt did not succeed.");
            if (i >= 0)
                Console.WriteLine($"{label},{i},{result.Json.Length},{storage.Array!.Length},{allocated}");
        }
    }
}
