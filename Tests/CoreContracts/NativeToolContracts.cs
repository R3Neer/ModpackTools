using System.Diagnostics;
using System.Globalization;
using System.Runtime.InteropServices;
using ModpackTools.Core;
using ModpackTools.Core.Processes;
using ModpackTools.Core.Transactions;

internal static class NativeToolContracts
{
    public static async Task VerifyAsync(bool nativeProcessCases = false)
    {
        var directory = Path.Combine(Path.GetTempPath(), "ModpackTools owned native processes " + Guid.NewGuid().ToString("N")); Directory.CreateDirectory(directory);
        try
        {
            var missing = PackwizRefresh.Resolve(Path.Combine(directory, "missing.exe"), Environment.GetEnvironmentVariable("PATH"), Environment.ProcessPath);
            Assert(!missing.Available && missing.Source == "configured", "missing configured tool does not fall back");
            var root = Path.Combine(directory, "pack"); Directory.CreateDirectory(root);
            var project = ContentMaterializationInspection.Context(root); var state = Path.Combine(directory, "state"); string? retained = null;
            try
            {
                _ = await ProjectTransaction.ExecuteAsync<int>(project, state, (_, _) =>
                {
                    var error = new DomainException("Build.ProcessOwnershipUncertain", "synthetic uncertain owner", "inspect stage");
                    error.Data["ModpackTools.RetainStage"] = true; throw error;
                }, observer: value => { if (value.Phase == TransactionPhase.StageCopied) retained = value.Workspace; return ValueTask.CompletedTask; });
                throw new Exception("Uncertain owner accepted.");
            }
            catch (DomainException error) when (error.Id == "ModpackTools.Build.ProcessOwnershipUncertain") { }
            Assert(retained is not null && Directory.Exists(Path.Combine(retained, "stage")), "uncertain execution retains stage");
            try { _ = await ProjectTransaction.ExecuteAsync(project, state, (_, _) => Task.FromResult(0)); throw new Exception("Retained owner was cleaned."); }
            catch (DomainException error) when (error.Id == "ModpackTools.Transaction.ActiveToolRetained") { }
            // Simulate failure to persist the terminal retention marker. The
            // existing preparing marker must fail closed on the NEXT invocation.
            var failedRoot = Path.Combine(directory, "marker failure pack"); Directory.CreateDirectory(failedRoot);
            var failedProject = ContentMaterializationInspection.Context(failedRoot); string? failedWorkspace = null;
            try
            {
                _ = await ProjectTransaction.ExecuteAsync<int>(failedProject, state, (_, _) =>
                {
                    var owner = Path.Combine(failedWorkspace!, "owner.json");
                    if (OperatingSystem.IsWindows()) File.SetAttributes(owner, File.GetAttributes(owner) | FileAttributes.ReadOnly);
                    else
                    {
                        // POSIX can replace a read-only file in a writable directory.
                        // A directory in the publication slot deterministically rejects rename.
                        File.Move(owner, owner + ".saved");
                        Directory.CreateDirectory(owner);
                    }
                    var error = new DomainException("Build.ProcessOwnershipUncertain", "original uncertain execution", "retain stage"); error.Data["ModpackTools.RetainStage"] = true; throw error;
                }, observer: value => { if (value.Phase == TransactionPhase.StageCopied) failedWorkspace = value.Workspace; return ValueTask.CompletedTask; });
                throw new Exception("Retention marker failure accepted.");
            }
            catch (DomainException error) when (error.Id == "ModpackTools.Transaction.StageRetentionMarkerFailed")
            { Assert(error.Details?.Contains("original uncertain execution", StringComparison.Ordinal) == true && error.Details.Contains("Retention marker:", StringComparison.Ordinal), "retention marker failure keeps both causes"); }
            finally
            {
                if (failedWorkspace is not null)
                {
                    var owner = Path.Combine(failedWorkspace, "owner.json");
                    if (OperatingSystem.IsWindows()) File.SetAttributes(owner, File.GetAttributes(owner) & ~FileAttributes.ReadOnly);
                    else
                    {
                        Directory.Delete(owner);
                        File.Move(owner + ".saved", owner);
                    }
                }
            }
            try { _ = await ProjectTransaction.ExecuteAsync(failedProject, state, (_, _) => Task.FromResult(0)); throw new Exception("Unconfirmed preparation was deleted."); }
            catch (DomainException error) when (error.Id == "ModpackTools.Transaction.PreparationInterrupted") { }
            Assert(Directory.Exists(Path.Combine(failedWorkspace!, "stage")), "failed retention marker survives restart");
            // The remaining checks require the frozen Native host's private child
            // entry point; managed build execution is supplementary only.
            if (!nativeProcessCases) return;
            await VerifyOwnedProcessesAsync();
            var executable = Environment.ProcessPath!;
            File.WriteAllText(Path.Combine(root, "pack.toml"), "name=\"fixture\"\n[index]\nfile=\"missing.toml\"\n");
            try { _ = await PackwizRefresh.RefreshAsync(project, new(true, executable, "fixture", null), executable); throw new Exception("Exit-zero invalid refresh accepted."); }
            catch (DomainException error) when (error.Id == "ModpackTools.Build.InvalidRefresh") { }
        }
        finally { Directory.Delete(directory, true); }
    }

    internal static async Task VerifyOwnedProcessesAsync()
    {
        var executable = Environment.ProcessPath!;
        var root = Path.Combine(Path.GetTempPath(), "ModpackTools child processes " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            var result = await Run("both-ok", root);
            Assert(result.ExitCode == 0 && result.Stdout == "fixture stdout" + Environment.NewLine
                && result.Stderr == "fixture stderr" + Environment.NewLine, "separate stdout/stderr capture");
            await Fails(Run("both-fail", root), "ModpackTools.Build.ProcessFailed");
            await Fails(Run("flood", root, new(MaximumOutputBytes: 16)), "ModpackTools.Build.ProcessOutputLimit");
            await Fails(Run("split-quota", root, new(MaximumOutputBytes: 12)), "ModpackTools.Build.ProcessOutputLimit");
            result = await Run("split-quota", root, new(MaximumOutputBytes: 16));
            Assert(result.Stdout == "12345678" && result.Stderr == "12345678", "combined output accepts the exact quota");

            var cancelled = Directory.CreateDirectory(Path.Combine(root, "cancelled")).FullName;
            using (var cancellation = new CancellationTokenSource())
            {
                var operation = Run("spawn-and-hang", cancelled, cancellation: cancellation.Token);
                await AwaitFixtureAsync(cancelled);
                cancellation.Cancel();
                await Fails(operation, "ModpackTools.Core.OperationCancelled");
            }
            await AssertStoppedAsync(cancelled);

            var timeout = Directory.CreateDirectory(Path.Combine(root, "deadline")).FullName;
            var timeoutFixture = OperatingSystem.IsWindows() ? "spawn-and-hang" : "spawn-and-exit";
            await Fails(Run(timeoutFixture, timeout, new(TimeoutMilliseconds: 3000)), "ModpackTools.Build.ProcessTimeout");
            await AssertStoppedAsync(timeout);

            var successful = Directory.CreateDirectory(Path.Combine(root, "successful")).FullName;
            result = await Run("spawn-without-inheriting-pipes", successful, new(TimeoutMilliseconds: 15000));
            Assert(result.ExitCode == 0, "short-lived tool completes with a descendant that closed the protocol pipes");
            await AssertStoppedAsync(successful);

            await VerifyDetachedViewerAsync(executable, Directory.CreateDirectory(Path.Combine(root, "visible 雪")).FullName);

            if (!OperatingSystem.IsWindows())
            {
                await VerifyAbruptDeathAsync(executable, Directory.CreateDirectory(Path.Combine(root, "lost caller")).FullName, killHelper: false);
                await VerifyAbruptDeathAsync(executable, Directory.CreateDirectory(Path.Combine(root, "lost helper")).FullName, killHelper: true);
            }
            if (OperatingSystem.IsLinux())
            {
                var paused = Directory.CreateDirectory(Path.Combine(root, "suspended worker")).FullName;
                await VerifySuspendedWorkerAsync(executable, paused);
                await VerifyLossOfBothMonitorsAsync(executable, Directory.CreateDirectory(Path.Combine(root, "lost monitors")).FullName);
            }
        }
        finally { Directory.Delete(root, true); }

        Task<NativeToolResult> Run(string mode, string directory, NativeToolLimits? limits = null, CancellationToken cancellation = default) =>
            NativeTool.RunAsync(executable, ["--tool-fixture", mode], directory, executable, limits, cancellation);
    }

    internal static async Task VerifyChildReapingAsync()
    {
        Assert(OperatingSystem.IsLinux() && NativeTool.TryEnableLinuxChildReaping(), "test host became a Linux child subreaper");
        var executable = Environment.ProcessPath!;
        var root = Path.Combine(Path.GetTempPath(), "ModpackTools child reaping " + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var unrelated = Process.Start(new ProcessStartInfo(executable)
            {
                UseShellExecute = false, WorkingDirectory = root, RedirectStandardOutput = true, RedirectStandardError = true,
                ArgumentList = { "--tool-fixture", "both-fail" }
            }) ?? throw new Exception("Unrelated control process did not start");

            var baseline = (await RunDriverAsync(executable, root, "disabled")).Single();
            Assert(ReadLinuxState(baseline.Guard) == ('Z', Environment.ProcessId), "unconfigured caller leaves a dead guard for its ancestor");
            Assert(WaitForChild(-baseline.Group, 0, 1) == baseline.Guard, "test subreaper collected the unconfigured guard");

            var enabled = await RunDriverAsync(executable, root, "enable");
            Assert(enabled.Length == 6, "six concurrent tools finished");
            foreach (var (group, guard) in enabled) AssertReaped(group, guard);

            using var cancel = new CancellationTokenSource();
            var cancelled = NativeTool.RunAsync(executable, ["--tool-fixture", "spawn-and-hang"], root, executable, cancellation: cancel.Token);
            await AwaitFixtureAsync(root);
            int cancelledGroup = ReadPid(root, "fixture-helper.pid");
            int cancelledGuard = FindLinuxGuard(cancelledGroup, ReadPid(root, "fixture-parent.pid"));
            cancel.Cancel();
            await Fails(cancelled, "ModpackTools.Core.OperationCancelled");
            await AssertStoppedAsync(root);
            AssertReaped(cancelledGroup, cancelledGuard);

            await unrelated.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            Assert(unrelated.ExitCode == 7, "group reaping left the unrelated child's exit status available");
        }
        finally { Directory.Delete(root, true); }
    }

    private static async Task<(int Group, int Guard)[]> RunDriverAsync(string executable, string directory, string optIn)
    {
        using var driver = Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = false, WorkingDirectory = directory, RedirectStandardOutput = true, RedirectStandardError = true,
            ArgumentList = { "--tool-fixture", "child-reaping-driver", optIn }
        }) ?? throw new Exception("Native reaping driver did not start");
        var stdout = driver.StandardOutput.ReadToEndAsync();
        var stderr = driver.StandardError.ReadToEndAsync();
        try
        {
            await Task.WhenAll(stdout, stderr, driver.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(20));
            Assert(driver.ExitCode == 0 && stderr.Result.Length == 0, "native reaping driver succeeded");
            return stdout.Result.Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries).Select(line =>
            {
                var ids = line.Split(' ');
                return (int.Parse(ids[0], CultureInfo.InvariantCulture), int.Parse(ids[1], CultureInfo.InvariantCulture));
            }).ToArray();
        }
        finally { if (!driver.HasExited) driver.Kill(entireProcessTree: false); }
    }

    private static void AssertReaped(int group, int guard)
    {
        Assert(ReadLinuxState(guard) is null, "opted-in caller collected its guard");
        Assert(WaitForChild(-group, 0, 1) == -1 && Marshal.GetLastPInvokeError() == 10, "owned group left no adopted children");
    }

    private static async Task VerifyAbruptDeathAsync(string executable, string directory, bool killHelper)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, WorkingDirectory = directory, RedirectStandardError = true,
            ArgumentList = { "--tool-fixture", "owned-process-driver" }
        };
        using var caller = Process.Start(start) ?? throw new Exception("Native process driver did not start");
        var stderr = caller.StandardError.ReadToEndAsync();
        try
        {
            await AwaitFixtureAsync(directory);
            if (killHelper)
            {
                using var helper = Process.GetProcessById(ReadPid(directory, "fixture-helper.pid"));
                Assert(helper.Id != caller.Id, "worker is an independent process");
                helper.Kill(entireProcessTree: false);
            }
            else caller.Kill(entireProcessTree: false);

            await caller.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            await AssertStoppedAsync(directory);
            if (killHelper)
                Assert(caller.ExitCode == 1 && (await stderr.WaitAsync(TimeSpan.FromSeconds(15))).Trim() == "ModpackTools.Build.InvalidHelperResult",
                    "early helper death reports failure after confirming the group stopped");
        }
        finally
        {
            if (!caller.HasExited) caller.Kill(entireProcessTree: false);
        }
    }

    private static async Task VerifyLossOfBothMonitorsAsync(string executable, string directory)
    {
        var start = new ProcessStartInfo(executable)
        {
            UseShellExecute = false, WorkingDirectory = directory, RedirectStandardError = true,
            ArgumentList = { "--tool-fixture", "owned-process-driver", "fault" }
        };
        using var caller = Process.Start(start) ?? throw new Exception("Native process driver did not start");
        var stderr = caller.StandardError.ReadToEndAsync();
        int helper = 0;
        int guard = 0;
        try
        {
            await AwaitFixtureAsync(directory);
            helper = ReadPid(directory, "fixture-helper.pid");
            int tool = ReadPid(directory, "fixture-parent.pid");
            guard = FindLinuxGuard(helper, tool);

            const int stop = 19; // SIGSTOP on Linux.
            Assert(Signal(helper, stop) == 0 && Signal(guard, stop) == 0, "both dedicated monitors were stopped for the fault injection");
            await WaitAsync(() => ReadLinuxState(helper)?.State == 'T' && ReadLinuxState(guard)?.State == 'T', "both monitors are suspended");
            KillFixture(helper);
            KillFixture(guard);

            await caller.WaitForExitAsync().WaitAsync(TimeSpan.FromSeconds(15));
            var failure = (await stderr.WaitAsync(TimeSpan.FromSeconds(15))).Split(Environment.NewLine, StringSplitOptions.RemoveEmptyEntries);
            Assert(caller.ExitCode == 1 && failure.SequenceEqual(["ModpackTools.Build.ProcessOwnershipUncertain", "retain stage"]),
                "unconfirmed termination signals transaction retention");
            Assert(!Stopped(tool), "the retained fixture actually has a surviving owner");
        }
        finally
        {
            foreach (var pid in FixturePids.Select(name => ReadPid(directory, name)).Append(helper).Append(guard).Append(caller.Id))
                KillFixture(pid);
        }
        await AssertStoppedAsync(directory);
    }

    private static async Task VerifySuspendedWorkerAsync(string executable, string directory)
    {
        using var cancellation = new CancellationTokenSource();
        var operation = NativeTool.RunAsync(executable, ["--tool-fixture", "spawn-and-hang"], directory,
            executable, cancellation: cancellation.Token);
        int worker = 0;
        try
        {
            await AwaitFixtureAsync(directory);
            worker = ReadPid(directory, "fixture-helper.pid");
            const int stop = 19; // SIGSTOP on Linux.
            Assert(Signal(worker, stop) == 0, "the native tool worker was stopped for the fault injection");
            await WaitAsync(() => ReadLinuxState(worker)?.State == 'T', "the native tool worker is suspended");
            cancellation.Cancel();
            await Fails(operation, "ModpackTools.Core.OperationCancelled");
            await AssertStoppedAsync(directory);
        }
        finally
        {
            cancellation.Cancel();
            if (worker > 1 && ReadLinuxState(worker)?.State == 'T') KillFixture(worker);
        }
    }

    private static async Task VerifyDetachedViewerAsync(string executable, string directory)
    {
        var marker = Path.Combine(directory, "viewer.ready");
        using var driver = WindowsProcess.StartNew(new(executable)
        {
            UseShellExecute = false,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            ArgumentList = { "--tool-fixture", "detached-viewer-driver", directory }
        });
        var stdout = driver.StandardOutput.ReadToEndAsync();
        var stderr = driver.StandardError.ReadToEndAsync();
        int viewer = 0;
        try
        {
            await Task.WhenAll(stdout, stderr, driver.WaitForExitAsync()).WaitAsync(TimeSpan.FromSeconds(5));
            Assert(driver.ExitCode == 0 && stdout.Result == "{\"detached\":true}" + Environment.NewLine && stderr.Result.Length == 0,
                "the viewer cannot write to or keep the caller's protocol pipes open");
            await WaitAsync(() => File.Exists(marker), "the viewer used all three standard streams after detaching");
            viewer = ReadPid(directory, "viewer.pid");
            Assert(viewer > 1 && !Stopped(viewer), "the viewer still runs after the caller exits");
        }
        finally
        {
            driver.StandardInput.Close();
            File.WriteAllText(Path.Combine(directory, "viewer.release"), "");
            if (!driver.HasExited) driver.Kill(entireProcessTree: true);
            if (viewer == 0) viewer = ReadPid(directory, "viewer.pid");
            if (viewer > 1) await WaitAsync(() => Stopped(viewer), "the detached fixture exited");
        }
        try
        {
            WindowsProcess.StartDetached(Path.Combine(directory, "missing viewer.exe"));
            throw new Exception("A detached viewer start failure was accepted");
        }
        catch (System.ComponentModel.Win32Exception) { }
    }

    private static void KillFixture(int pid)
    {
        if (pid <= 1) return;
        try
        {
            using var process = Process.GetProcessById(pid);
            if (!process.HasExited) process.Kill(entireProcessTree: false);
        }
        catch (ArgumentException) { }
    }

    [DllImport("libc", EntryPoint = "kill")]
    private static extern int Signal(int pid, int signal);

    [DllImport("libc", EntryPoint = "waitpid", SetLastError = true)]
    private static extern int WaitForChild(int pid, nint status, int flags);

    private static async Task Fails(Task<NativeToolResult> operation, string id)
    {
        try { _ = await operation.WaitAsync(TimeSpan.FromSeconds(20)); throw new Exception("Tool failure accepted: " + id); }
        catch (DomainException error) when (error.Id == id) { }
    }

    private static Task AwaitFixtureAsync(string directory) => WaitAsync(() =>
        FixturePids.All(name => ReadPid(directory, name) > 1), "tool, child and grandchild started");

    private static async Task AssertStoppedAsync(string directory)
    {
        await AwaitFixtureAsync(directory);
        var pids = FixturePids.Select(name => ReadPid(directory, name)).ToArray();
        await WaitAsync(() => pids.All(Stopped), "tool, child and grandchild exited");
    }

    private static string[] FixturePids => ["fixture-parent.pid", "fixture-intermediate.pid", "fixture-writer.pid"];

    private static int ReadPid(string directory, string name)
    {
        try { return int.TryParse(File.ReadAllText(Path.Combine(directory, name)), CultureInfo.InvariantCulture, out int pid) ? pid : 0; }
        catch (FileNotFoundException) { return 0; }
    }

    private static bool Stopped(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            if (process.HasExited) return true;
            if (!OperatingSystem.IsLinux()) return false;
            var state = ReadLinuxState(pid)?.State;
            return state is null or 'Z' or 'X';
        }
        catch (Exception error) when (error is ArgumentException or FileNotFoundException or DirectoryNotFoundException) { return true; }
    }

    private static (char State, int Parent)? ReadLinuxState(int pid)
    {
        string stat;
        try { stat = File.ReadAllText($"/proc/{pid}/stat"); }
        catch (Exception error) when (error is FileNotFoundException or DirectoryNotFoundException) { return null; }
        var fields = stat[(stat.LastIndexOf(')') + 2)..].Split(' ', 3, StringSplitOptions.RemoveEmptyEntries);
        return (fields[0][0], int.Parse(fields[1], CultureInfo.InvariantCulture));
    }

    internal static int FindLinuxGuard(int helper, int tool) => Directory.EnumerateDirectories("/proc")
        .Select(path => int.TryParse(Path.GetFileName(path), CultureInfo.InvariantCulture, out int pid) ? pid : 0)
        .Single(pid => pid > 1 && pid != tool && ReadLinuxState(pid)?.Parent == helper);

    private static async Task WaitAsync(Func<bool> ready, string condition)
    {
        using var deadline = new CancellationTokenSource(10000);
        while (!ready())
        {
            Assert(!deadline.IsCancellationRequested, condition);
            await Task.Delay(20);
        }
    }

    private static void Assert(bool value, string label) { if (!value) throw new Exception("Native tool contract: " + label); }
}
