using ModpackTools.Core;
using ModpackTools.Core.Diagnostics;

namespace ModpackTools.Cli;

// The protocol and the direct CLI share the same routing and validation.
// Keep original spellings for response envelopes and use normalized keys only for dispatch.
internal sealed record CommandInvocation(string Name, string[] Arguments, PresentationOptions Options,
    string? ActiveProject, string? ReviewToken, DoctorRepairScope? DoctorScope)
{
    internal string Command => Name.ToLowerInvariant();
    internal string? Operation => Arguments.FirstOrDefault()?.ToLowerInvariant();
    internal bool IsHelp => HelpCommand.Applies(Name, Arguments);
    internal bool Has(string option) => Arguments.Contains(option, StringComparer.OrdinalIgnoreCase);
    // A terminal answer is not an argument supplied by the user. Only the
    // interactive coordinator can set this flag. The wire request has no such field.
    internal bool Confirmed { get; init; }
    internal bool Approved => Confirmed || Has("--yes");

    internal static CommandInvocation Parse(NativeRequest request)
    {
        var options = PresentationOptions.Parse(request.Arguments);
        var active = request.Context is null ? Environment.GetEnvironmentVariable("MODPACKTOOLS_PROJECT") : request.Context.ActiveProject;
        return new(options.Arguments.FirstOrDefault() ?? "", options.Arguments.Skip(1).ToArray(),
            options, active, request.ReviewToken, request.DoctorScope);
    }

    internal void ValidateReview()
    {
        if (DoctorScope is not null && (Command != "doctor" || !Has("--fix") || IsHelp))
            throw new DomainException("Doctor.InvalidScope", "Doctor repair scope requires doctor --fix", "submit a doctor repair phase without --help", "InvalidArgument");

        bool reviewable = (Command, Operation) is ("content", "remove") or ("self-update", _)
            || Command == "doctor" && DoctorScope == DoctorRepairScope.Project;
        if (ReviewToken is not null && (!reviewable || !Approved || Has("--dry-run") || IsHelp))
            throw new DomainException("Transaction.InvalidReview", "A review token requires content remove --yes, project doctor repair --yes or self-update --yes",
                "submit the reviewed operation without --dry-run or --help", "InvalidArgument");
    }
}
