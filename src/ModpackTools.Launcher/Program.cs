using System.Diagnostics;
using ModpackTools.Core;
using ModpackTools.Core.Distribution;
using ModpackTools.Core.Processes;

if (args is ["--launcher-protocol"]) { Console.WriteLine("1"); return 0; }

try
{
    var executable = Environment.ProcessPath ?? throw new InvalidOperationException("Launcher executable path is unavailable");
    var directory = Path.GetDirectoryName(executable)!;
    var parent = Path.GetDirectoryName(directory);
    var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
    var name = Path.GetFileName(directory);
    bool stable = name.Equals("bin", comparison) && parent is not null && HasInstallationRoot(parent);
    var applicationRoot = parent is null ? null : Path.GetDirectoryName(parent);
    bool versioned = Path.GetFileName(parent)?.Equals("versions", comparison) == true
        && applicationRoot is not null && HasInstallationRoot(applicationRoot);

    if (!stable && !versioned)
        return await LaunchAsync(NativePackageArchive.VerifyStandalone(directory), delegateLauncher: false).ConfigureAwait(false);

    NativeLaunchPin pin;
    await using (var admission = await NativeInstallationRoot.AcquireAsync(stable ? parent! : applicationRoot!).ConfigureAwait(false))
        pin = stable ? admission.PinCurrent() : admission.PinVersion(name);
    using (pin)
        return await LaunchAsync(pin.Directory, delegateLauncher: stable).ConfigureAwait(false);
}
catch (DomainException error)
{
    Console.Error.WriteLine(error.Id + ": " + error.Message + (error.Target is TextTarget target ? "\nTarget: " + target.Value : ""));
    return 1;
}
catch (Exception error) when (error is IOException or UnauthorizedAccessException or InvalidOperationException or NotSupportedException or System.ComponentModel.Win32Exception)
{
    Console.Error.WriteLine("ModpackTools.Installation.LaunchFailed: " + error.Message);
    return 1;
}

static bool HasInstallationRoot(string root) =>
    File.Exists(Path.Combine(root, "installation.json"))
    || File.Exists(Path.Combine(root, "bin", "bootstrap.json"))
    || (Directory.Exists(Path.Combine(root, "bin")) && Directory.Exists(Path.Combine(root, "versions"))
        && Directory.Exists(Path.Combine(root, "control")) && Directory.Exists(Path.Combine(root, "pins")));

async Task<int> LaunchAsync(string directory, bool delegateLauncher)
{
    var name = HostPlatform.Executable(delegateLauncher ? "modpack" : "modpacktools");
    var start = new ProcessStartInfo(Path.Combine(directory, name)) { UseShellExecute = false };
    if (!delegateLauncher)
    {
        var options = args.TakeWhile(argument => argument != "--").ToArray();
        if (!options.Contains("--no-human", StringComparer.Ordinal))
            start.ArgumentList.Add("--human");
        else if (!options.Contains("--json", StringComparer.Ordinal))
            start.ArgumentList.Add("--json");
    }
    foreach (var argument in args)
        start.ArgumentList.Add(argument);

    ConsoleCancelEventHandler keepPin = (_, signal) => signal.Cancel = true;
    Console.CancelKeyPress += keepPin;
    try
    {
        using var child = WindowsProcess.StartNew(start);
        await child.WaitForExitAsync().ConfigureAwait(false);
        return child.ExitCode;
    }
    finally
    {
        Console.CancelKeyPress -= keepPin;
    }
}
