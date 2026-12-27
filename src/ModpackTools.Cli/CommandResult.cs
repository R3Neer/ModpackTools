using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using ModpackTools.Core.Build;
using ModpackTools.Core.Diagnostics;
using ModpackTools.Core.Graph;
using ModpackTools.Core.Inventory;
using ModpackTools.Core;

namespace ModpackTools.Cli;

// Responses carry the original observation to the human renderer. No wire reparse,
// filesystem reread or second attempt at a committed operation is necessary.
internal union ResultView(HelpPresentation, VersionInfo, ProjectList, SessionEnvelope, ProjectStatusData,
    CategoryListData, PublicSearch, PublicVersionList, ConfigurationPresentation, InitialConfiguration, ProjectCreationPresentation,
    ProjectRegistrationPresentation, SelfUpdatePresentation, InventoryView, ChangesView, BuildView, DiffView, DoctorView);

internal sealed record InventoryView(PublicProject Project, NumberedInventorySelection Selection, GraphReport Health);
internal sealed record ChangesView(PublicTransaction Transaction, PublicInventoryItem[]? Resources,
    RemovalPresentation? Removal, ContentPlanPresentation? Plan);
internal sealed record BuildView(BuildResult Build, PublicTransactionDiagnostic[] Diagnostics, bool ShowLog);
internal sealed record DiffView(PublicProject Project, ProjectDiffResult Diff, PublicTransactionDiagnostic[] Diagnostics);
internal sealed record DoctorView(DoctorReport Report, DoctorRepairResult? Repair, DoctorProjectReviewPresentation? Review);

internal sealed record CommandResult(ReadOnlyMemory<byte> Json, ResultView? View)
{
    internal static CommandResult Encode<T>(T value, JsonTypeInfo<T> type, ResultView view, string operation)
    {
        using var buffer = new NativeOutputBuffer(operation, "reduce the reported data before retrying");
        JsonSerializer.Serialize(buffer, value, type);
        return buffer.Finish(view);
    }
}
