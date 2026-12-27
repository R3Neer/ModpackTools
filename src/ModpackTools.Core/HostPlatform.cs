using System.Runtime.InteropServices;

namespace ModpackTools.Core;

/// <summary>Identifies the native distribution for the current process.</summary>
public static partial class HostPlatform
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

    /// <summary>Checks the effective availability of a tool before presenting it to the user.</summary>
    public static bool IsExecutable(string path) => File.Exists(path) && (OperatingSystem.IsWindows() || Access(path, 1) == 0);

    [LibraryImport("libc", EntryPoint = "access", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int Access(string path, int mode);

    internal static string? FindExecutable(string stem, string? searchPath)
    {
        var file = Executable(stem);
        foreach (var entry in (searchPath ?? "").Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries).Take(10000))
        {
            try
            {
                var directory = OperatingSystem.IsWindows() ? entry.Trim('"') : entry;
                if (!Path.IsPathFullyQualified(directory)) continue;
                var candidate = Path.GetFullPath(Path.Combine(directory, file));
                if (IsExecutable(candidate)) return candidate;
            }
            catch (Exception error) when (error is ArgumentException or NotSupportedException or IOException) { }
        }
        return null;
    }

    /// <summary>Returns the current platform's executable file name for an extensionless stem.</summary>
    public static string Executable(string stem)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(stem);
        return OperatingSystem.IsWindows() ? stem + ".exe" : stem;
    }
}
