using ModpackTools.Core;

namespace ModpackTools.Cli;

internal sealed record CommandArguments(List<string> Positionals, Dictionary<string, string> Options)
{
    internal static bool HasOption(string[]? allowed, string name) =>
        allowed is not null && allowed.Contains(name, StringComparer.OrdinalIgnoreCase);

    internal static CommandArguments Parse(CommandRoute route, string[] arguments)
    {
        var positionals = new List<string>();
        var options = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        int start = route.Operations.Length == 0 ? 0 : 1;
        for (int i = start; i < arguments.Length; i++)
        {
            string token = arguments[i];
            if (!token.StartsWith("--", StringComparison.Ordinal))
            {
                positionals.Add(token);
                continue;
            }

            int equals = token.IndexOf('=');
            string name = equals < 0 ? token[2..] : token[2..equals];
            if (HasOption(route.Flags, name))
            {
                if (equals >= 0)
                    throw UnexpectedValue(route, name);
                options[name] = "";
                continue;
            }

            if (!HasOption(route.Values, name))
                throw new DomainException("Option.Unknown", $"Option '--{name}' is not recognized for this command",
                    "run the command with --help", target: name);

            // Protocol 1 accepts empty attached values and the last occurrence wins.
            if (equals >= 0)
                options[name] = token[(equals + 1)..];
            else if (++i < arguments.Length && !arguments[i].StartsWith("--", StringComparison.Ordinal))
                options[name] = arguments[i];
            else
                throw new DomainException("Option.MissingValue", $"Option '--{name}' requires a value",
                    $"--{name} <value>", target: name);
        }
        return new(positionals, options);
    }

    private static DomainException UnexpectedValue(CommandRoute route, string name)
    {
        // Keep the historical diagnostic spelling for the pin/unpin and doctor routes.
        string display = route.Name == "content" && route.Operations.Contains("pin") ? "dry-run" : name;
        string hint = route.Name == "doctor" ? $"--{name}" : $"use --{display} without an attached value";
        return new("Option.UnexpectedValue", $"Option '--{display}' does not accept a value", hint, target: name);
    }
}
