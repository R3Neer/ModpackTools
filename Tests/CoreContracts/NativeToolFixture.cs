using System.Diagnostics;
using System.Runtime.InteropServices;
using ModpackTools.Core;
using ModpackTools.Core.Processes;

internal static class NativeToolFixture
{
    public static int Init(string[] args)
    {
        string Value(string flag) { var index = Array.IndexOf(args, flag); return index < 0 || index + 1 == args.Length ? "" : args[index + 1]; }
        var name = Value("--name"); var loader = Value("--modloader"); var version = Value("--" + loader + "-version");
        if (version.Length == 0) version = "fixture-latest";
        var evidence = Environment.GetEnvironmentVariable("MODPACKTOOLS_TEST_INIT_ARGUMENTS_PATH");
        if (!string.IsNullOrEmpty(evidence))
        {
            using var stream = File.Create(evidence); using var writer = new System.Text.Json.Utf8JsonWriter(stream);
            writer.WriteStartArray(); foreach (var argument in args) writer.WriteStringValue(argument); writer.WriteEndArray();
        }
        var utf8 = new System.Text.UTF8Encoding(false);
        File.WriteAllText("pack.toml", $"name=\"{name}\"\nversion=\"{Value("--version")}\"\n[index]\nfile=\"index.toml\"\n[versions]\nminecraft=\"{Value("--mc-version")}\"\n{loader}=\"{version}\"\n", utf8);
        File.WriteAllText("index.toml", "hash-format=\"sha256\"\nfiles=[]\n", utf8);
        if (name == "Fail Pack") return Run(["both-fail"]);
        return 0;
    }
    public static int Refresh() => Environment.GetEnvironmentVariable("MODPACKTOOLS_TEST_PACKWIZ_PATH") is { Length: > 0 } ? Forward(["refresh"])
        : File.Exists("fixture-refresh-fail.marker") ? Run(["both-fail"]) : Run(["zero-invalid"]);
    public static int Export(string[] args)
    {
        if (args is not ["modrinth", "export", "--output", var output]) return 9;
        if (Environment.GetEnvironmentVariable("MODPACKTOOLS_TEST_EXPORT_ARCHIVE_PATH") is not { Length: > 0 } preset) return Forward(args);
        var root = Path.GetFullPath(Environment.CurrentDirectory).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar;
        if (!Path.IsPathFullyQualified(output) || !Path.GetFullPath(output).StartsWith(root, StringComparison.OrdinalIgnoreCase)
            || !output.EndsWith(".mrpack", StringComparison.Ordinal)) return 9;
        File.Copy(preset, output, overwrite: false); return 0;
    }
    private static int Forward(string[] args)
    {
        var executable = Environment.GetEnvironmentVariable("MODPACKTOOLS_TEST_PACKWIZ_PATH");
        if (string.IsNullOrEmpty(executable) || !File.Exists(executable)) return 9;
        if (args is ["refresh"] && Environment.GetEnvironmentVariable("MODPACKTOOLS_TEST_REFRESH_LOG") is { Length: > 0 } log)
            File.AppendAllText(log, "refresh\n");
        var start = new ProcessStartInfo(executable) { UseShellExecute = false, CreateNoWindow = true, WorkingDirectory = Environment.CurrentDirectory };
        foreach (var argument in args) start.ArgumentList.Add(argument);
        using var process = Process.Start(start) ?? throw new IOException("Fixture Packwiz failed to start."); process.WaitForExit(); return process.ExitCode;
    }
    public static int Run(string[] args)
    {
        var mode = args.FirstOrDefault() ?? "zero-invalid";
        switch (mode)
        {
            case "roundtrip":
                File.WriteAllText("relative-marker.txt", "correct cwd");
                Console.Error.WriteLine("fixture stderr");
                using (var writer = new System.Text.Json.Utf8JsonWriter(Console.OpenStandardOutput()))
                {
                    writer.WriteStartObject(); writer.WriteString("environment", Environment.GetEnvironmentVariable("MODPACKTOOLS_PROCESS_TEST"));
                    writer.WriteStartArray("arguments"); foreach (var value in args.Skip(1)) writer.WriteStringValue(value);
                    writer.WriteEndArray(); writer.WriteEndObject();
                }
                return 0;
            case "both-fail": Console.WriteLine("fixture stdout"); Console.Error.WriteLine("fixture stderr"); return 7;
            case "both-ok": Console.WriteLine("fixture stdout"); Console.Error.WriteLine("fixture stderr"); return 0;
            case "flood":
                for (var index = 0; index < 32; index++) { Console.Out.Write(new string('o', 8192)); Console.Error.Write(new string('e', 8192)); }
                return 0;
            case "split-quota": Console.Out.Write("12345678"); Console.Error.Write("12345678"); return 0;
            case "detached-viewer-driver":
                WindowsProcess.StartDetached(Environment.ProcessPath!, "--tool-fixture", "detached-viewer", args[1]);
                Console.WriteLine("{\"detached\":true}");
                return 0;
            case "detached-viewer":
                return RunDetachedViewer(args[1]);
            case "report-linux-guard":
                int helper = GetParentProcess();
                Console.WriteLine($"{helper} {NativeToolContracts.FindLinuxGuard(helper, Environment.ProcessId)}");
                return 0;
            case "child-reaping-driver":
                bool enabled = args.Contains("enable");
                if (enabled && !NativeTool.TryEnableLinuxChildReaping()) return 8;
                var executable = Environment.ProcessPath!;
                var operations = Enumerable.Range(0, enabled ? 6 : 1).Select(_ =>
                    NativeTool.RunAsync(executable, ["--tool-fixture", "report-linux-guard"], Environment.CurrentDirectory, executable));
                foreach (var result in Task.WhenAll(operations).GetAwaiter().GetResult()) Console.Write(result.Stdout);
                return 0;
            case "owned-process-driver":
                try
                {
                    var host = Environment.ProcessPath!;
                    _ = NativeTool.RunAsync(host, ["--tool-fixture", "spawn-and-hang"], Environment.CurrentDirectory, host,
                        new(TimeoutMilliseconds: 30000, CleanupMilliseconds: args.Contains("fault") ? 300 : 10000)).GetAwaiter().GetResult();
                    return 0;
                }
                catch (DomainException error)
                {
                    Console.Error.WriteLine(error.Id);
                    if (error.Data["ModpackTools.RetainStage"] is true) Console.Error.WriteLine("retain stage");
                    return 1;
                }
            case "writer":
                WritePid("fixture-writer.pid", Environment.ProcessId);
                while (true) { File.AppendAllText("fixture-writer.log", "owned\n"); Thread.Sleep(20); }
            case "writer-parent":
                using (StartFixture("writer", redirect: false))
                {
                    WritePid("fixture-intermediate.pid", Environment.ProcessId);
                    Thread.Sleep(Timeout.Infinite);
                    return 0;
                }
            case "spawn-and-exit":
            case "spawn-and-hang":
            case "spawn-without-inheriting-pipes":
                using (StartFixture("writer-parent", redirect: mode == "spawn-without-inheriting-pipes"))
                {
                    var wait = Stopwatch.StartNew();
                    while ((!File.Exists("fixture-writer.pid") || !File.Exists("fixture-intermediate.pid")) && wait.ElapsedMilliseconds < 5000) Thread.Sleep(10);
                    if (!File.Exists("fixture-writer.pid") || !File.Exists("fixture-intermediate.pid")) return 8;
                    if (!OperatingSystem.IsWindows()) WritePid("fixture-helper.pid", GetParentProcess());
                    WritePid("fixture-parent.pid", Environment.ProcessId);
                    if (mode != "spawn-and-hang") return 0;
                    Thread.Sleep(Timeout.Infinite); return 0;
                }
            case "hang": WritePid("fixture-parent.pid", Environment.ProcessId); Thread.Sleep(Timeout.Infinite); return 0;
            case "zero-invalid": return 0;
            default: return 9;
        }
    }

    private static int RunDetachedViewer(string directory)
    {
        WritePid(Path.Combine(directory, "viewer.pid"), Environment.ProcessId);
        using var input = Console.OpenStandardInput();
        if (input.ReadByte() != -1) return 7;
        Console.WriteLine("viewer stdout");
        Console.Error.WriteLine("viewer stderr");
        File.WriteAllText(Path.Combine(directory, "viewer.ready"), "standard streams closed");
        var wait = Stopwatch.StartNew();
        while (!File.Exists(Path.Combine(directory, "viewer.release")) && wait.Elapsed < TimeSpan.FromSeconds(15))
            Thread.Sleep(20);
        return 0;
    }

    private static IDisposable StartFixture(string mode, bool redirect)
    {
        var start = new ProcessStartInfo(Environment.ProcessPath!)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WorkingDirectory = Environment.CurrentDirectory,
            RedirectStandardInput = redirect,
            RedirectStandardOutput = redirect,
            RedirectStandardError = redirect,
            ArgumentList = { "--tool-fixture", mode }
        };
        // Redirecting the three standard streams alone does not clear unrelated
        // inheritable handles on Windows. The explicit handle list models a
        // descendant that really has closed every pipe owned by the tool.
        if (OperatingSystem.IsWindows() && redirect) return WindowsProcess.StartNew(start);
        return Process.Start(start) ?? throw new IOException("Fixture child failed to start.");
    }

    private static void WritePid(string path, int pid) =>
        File.WriteAllText(path, pid.ToString(System.Globalization.CultureInfo.InvariantCulture));

    [DllImport("libc", EntryPoint = "getppid")]
    private static extern int GetParentProcess();
}
