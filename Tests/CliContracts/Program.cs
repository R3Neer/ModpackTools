using System.Text.Json;
using ModpackTools.Cli;
using ModpackTools.Core;
using ModpackTools.Core.Diagnostics;
using ModpackTools.Core.Resolution;

if (args is ["--measure-receipts" or "--verify-receipts"])
{
    await ReceiptMeasurements.RunAsync(verify: args[0] == "--verify-receipts");
    return;
}

// These tests bind arguments without touching the filesystem or contacting a provider.
CheckCatalogue();
CheckRequests();
CheckAuthorization();
Console.WriteLine("CLI syntax, catalogue and review contracts passed");

static void CheckCatalogue()
{
    using var payload = JsonDocument.Parse(HelpCommand.Run("--help", []).Json);
    var commands = payload.RootElement.GetProperty("presentation").GetProperty("help").GetProperty("commands");
    var names = commands.EnumerateArray().Select(c => c.GetProperty("name").GetString()).ToHashSet();
    Check(names.SetEquals(CommandRouter.Routes.Select(route => route.Name)), "Help and dispatch disagree.");
    foreach (var group in CommandRouter.Routes.GroupBy(route => route.Name))
    {
        var entry = commands.EnumerateArray().Single(c => c.GetProperty("name").GetString() == group.Key);
        var usage = entry.GetProperty("usage").EnumerateArray().Select(row => row.GetString());
        Check(usage.SequenceEqual(group.SelectMany(route => route.Usage)), "Help order changed.");
        var operations = new HashSet<string>();
        foreach (var route in group)
        {
            Check(route.Operations.Length > 0 || group.Count() == 1, "A catch-all route masks other handlers.");
            Check(route.Operations.All(operations.Add), "Duplicate operation.");
            Check(route.Usage.All(line => line.StartsWith($"modpack {route.Name}", StringComparison.Ordinal)), "Wrong help topic.");
            string[] prefix = route.Operations.Length == 0 ? [] : [route.Operations[0]];
            HashSet<string> options = new(StringComparer.OrdinalIgnoreCase);
            foreach (string flag in route.Flags ?? [])
            {
                Check(options.Add(flag), "Duplicate switch.");
                var result = CommandArguments.Parse(route, [.. prefix, $"--{flag.ToUpperInvariant()}"]);
                Check(result.Options.ContainsKey(flag) && result.Positionals.Count == 0, "Switch lost.");
                Reject("Option.UnexpectedValue", () => CommandArguments.Parse(route, [.. prefix, $"--{flag}="]));
            }
            foreach (string option in route.Values ?? [])
            {
                Check(options.Add(option), "Option declared twice.");
                var result = CommandArguments.Parse(route,
                    [.. prefix, $"--{option}", "first", "arg", $"--{option.ToUpperInvariant()}=last=value"]);
                Check(result.Options[option] == "last=value" && result.Positionals is ["arg"], "Value binding changed.");
                Check(CommandArguments.Parse(route, [.. prefix, $"--{option}="]).Options[option] == "", "Empty value lost.");
                Reject("Option.MissingValue", () => CommandArguments.Parse(route, [.. prefix, $"--{option}", "--bad"]));
            }
            Reject("Option.Unknown", () => CommandArguments.Parse(route, [.. prefix, "--unknown"]));
        }
    }
}

static void CheckRequests()
{
    static ContentOperationRequest Bind(params string[] args)
    {
        var request = CommandInvocation.Parse(new(args, new("active"), null, null));
        var route = CommandRouter.Routes.Single(row => row.Name == request.Command && row.Operations.Contains(request.Operation));
        return ContentMutationCommand.Bind(new CommandContext(request, route));
    }

    var add = Bind("CONTENT", "ADD", "demo", "extra", "-p", "project", "--category=perf", "--enable-at", "3", "-n");
    Check(add is { DryRun: true, Category: "perf", EnableAt: 3, Plan.Operation: ContentPlanOperation.Add }
        && add.Plan.Selectors is ["demo", "extra"], "Add request mixes project or syntax with selectors.");
    var update = Bind("content", "update", "--all", "--strict", "--type=mod", "--allow-downgrade");
    Check(update.Plan is { Operation: ContentPlanOperation.Update, All: true, Strict: true, Type: "mod",
        AllowDowngrade: true, Selectors.Length: 0 }, "Update request lost policy.");
    Reject("Option.InvalidPosition", () => Bind("content", "add", "demo", "--enable-at", "0"));
    Reject("Option.ForbiddenCombination", () => Bind("content", "update", "demo", "--all"));
    Reject("Option.VersionTargetConflict", () => Bind("content", "update", "demo", "extra", "--to=v2"));
    Reject("Option.Duplicate", () => PresentationOptions.Parse(["-p", "first", "--project=second"]));
}

static void CheckAuthorization()
{
    static void CheckReview(string[] arguments, DoctorRepairScope? scope = null) =>
        CommandInvocation.Parse(new(arguments, new(null), "review", scope)).ValidateReview();

    CheckReview(["content", "remove", "item", "-y"]);
    CheckReview(["doctor", "--fix", "-y"], DoctorRepairScope.Project);
    CheckReview(["self-update", "--yes"]);
    var pending = CommandInvocation.Parse(new(["content", "remove", "item"], null, "review", null));
    var confirmed = pending with { Confirmed = true };
    confirmed.ValidateReview();
    Check(confirmed.Approved && confirmed.Arguments is ["remove", "item"] && !pending.Approved,
        "A terminal answer must preserve the original arguments and the pending request.");
    Reject("Transaction.InvalidReview", () => CheckReview(["content", "remove", "item"]));
    Reject("Transaction.InvalidReview", () => CheckReview(["content", "remove", "item", "--yes", "-n"]));
    Reject("Transaction.InvalidReview", () => CheckReview(["doctor", "--fix", "-y"], DoctorRepairScope.Environment));
    Reject("Doctor.InvalidScope", () => CheckReview(["build", "--yes"], DoctorRepairScope.Project));
}

static void Reject(string expected, Action action)
{
    try { action(); }
    catch (DomainException error) when (error.Id == "ModpackTools." + expected) { return; }
    throw new Exception($"Expected {expected}.");
}

static void Check(bool success, string message)
{
    if (!success) throw new Exception(message);
}
