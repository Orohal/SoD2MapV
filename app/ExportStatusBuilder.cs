namespace SoD2MapViewer;

/// <summary>WinForms-free inputs for the status line written after a successful pak export.</summary>
public sealed record ExportStatusInput(
    string PakPath,
    int EditedCount,
    int FailureCount,
    string? TgcPakPath,
    int? CookedPatched,
    int? CookedMissing,
    int SiteMapCount);

public static class ExportStatusBuilder
{
    // CookedMissing is intentionally not rendered here: the original status line only used
    // CookedPatched (Missing is reported by ExportSummaryBuilder and the patch status lines).
    public static string Build(ExportStatusInput input)
        => $"exported {input.EditedCount - input.FailureCount}/{input.EditedCount:N0} object(s) -> {input.PakPath}" +
           (input.TgcPakPath != null
               ? $" + tag database (JSON+cooked{(input.CookedPatched != null ? $", {input.CookedPatched} position(s)" : "")}) -> {input.TgcPakPath}"
               : "") +
           (input.SiteMapCount > 0 ? $" + {input.SiteMapCount} site map(s) (auto multi-map)" : "");
}
