namespace ModpackTools.Core;

/// <summary>Configuration and recovery locations shared by the CLI and installer.</summary>
public static class ToolPaths
{
    public static string ConfigurationHome => DirectoryFor("MODPACKTOOLS_CONFIG_HOME", state: false);
    public static string StateHome => DirectoryFor("MODPACKTOOLS_STATE_HOME", state: true);

    private static string DirectoryFor(string variable, bool state)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        if (!string.IsNullOrWhiteSpace(path)) return Path.GetFullPath(path);

        if (OperatingSystem.IsWindows())
        {
            var local = UserDirectory(Environment.SpecialFolder.LocalApplicationData);
            return Path.Combine(local, "ModpackTools", state ? "native-state" : "");
        }
        var home = UserDirectory(Environment.SpecialFolder.UserProfile);
        if (OperatingSystem.IsMacOS())
            return Path.Combine(home, "Library", "Application Support", "ModpackTools", state ? "native-state" : "");

        var xdg = Environment.GetEnvironmentVariable(state ? "XDG_STATE_HOME" : "XDG_CONFIG_HOME");
        var root = !string.IsNullOrEmpty(xdg) && Path.IsPathFullyQualified(xdg) ? xdg
            : state ? Path.Combine(home, ".local", "state") : Path.Combine(home, ".config");
        return Path.Combine(root, "modpacktools");
    }

    private static string UserDirectory(Environment.SpecialFolder folder)
    {
        var directory = Environment.GetFolderPath(folder, Environment.SpecialFolderOption.DoNotVerify);
        if (!Path.IsPathFullyQualified(directory))
            throw new DomainException("Configuration.MissingHome", "The current user's application directory is unavailable",
                "set MODPACKTOOLS_CONFIG_HOME and MODPACKTOOLS_STATE_HOME to writable directories", "ObjectNotFound");
        return directory;
    }
}
