using System.Runtime.InteropServices;

namespace ModpackTools.Core;

/// <summary>Identifies the native distribution for the current process.</summary>
public static class HostPlatform
{
    /// <summary>Gets the runtime identifier of the current native distribution.</summary>
    public static string Rid => RuntimeInformation.ProcessArchitecture switch
    {
        Architecture.X64 when OperatingSystem.IsWindows() => "win-x64",
        Architecture.X64 when OperatingSystem.IsLinux() => "linux-x64",
        Architecture.Arm64 when OperatingSystem.IsMacOS() => "osx-arm64",
        _ => throw new PlatformNotSupportedException("ModpackTools supports Windows x64, Linux x64 and macOS arm64.")
    };

    internal static StringComparison PathComparison { get; } =
        OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;

    /// <summary>Returns the current platform's executable file name for an extensionless stem.</summary>
    public static string Executable(string stem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stem);
        return OperatingSystem.IsWindows() ? stem + ".exe" : stem;
    }
}
