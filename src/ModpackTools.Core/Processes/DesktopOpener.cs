namespace ModpackTools.Core.Processes;

public static class DesktopOpener
{
    public static void Reveal(string path)
    {
        if (!Path.IsPathFullyQualified(path))
            throw new ArgumentException("Revealing an archive requires an absolute path", nameof(path));

        if (OperatingSystem.IsWindows())
            WindowsProcess.StartDetached(Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "explorer.exe"), "/select," + path);
        else if (OperatingSystem.IsMacOS())
            WindowsProcess.StartDetached("/usr/bin/open", "-R", path);
        else if (OperatingSystem.IsLinux())
            WindowsProcess.StartDetached("/usr/bin/xdg-open", Path.GetDirectoryName(path)!);
        else
            throw new PlatformNotSupportedException("The desktop opener is unavailable on this operating system");
    }
}
