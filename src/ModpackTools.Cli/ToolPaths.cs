namespace ModpackTools.Cli;

internal static class ToolPaths
{
    internal static string ConfigurationHome => DirectoryFor("MODPACKTOOLS_CONFIG_HOME", "");
    internal static string StateHome => DirectoryFor("MODPACKTOOLS_STATE_HOME", "native-state");

    private static string DirectoryFor(string variable, string child)
    {
        var path = Environment.GetEnvironmentVariable(variable);
        return Path.GetFullPath(string.IsNullOrWhiteSpace(path)
            ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "ModpackTools", child)
            : path);
    }
}
