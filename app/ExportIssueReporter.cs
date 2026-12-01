namespace SoD2MapViewer;

public sealed record ExportIssueReport(
    IReadOnlyList<string> WarningStatusLines,
    string? FailureDialogMessage,
    string? FailureStatusMessage);

public static class ExportIssueReporter
{
    public static ExportIssueReport Build(
        IReadOnlyList<string> warnings,
        IReadOnlyList<string> failures)
    {
        var warningLines = new List<string>();
        if (warnings.Count > 0)
        {
            foreach (var w in warnings.Take(8)) warningLines.Add("WARN " + w);
            if (warnings.Count > 8) warningLines.Add($"… und {warnings.Count - 8} weitere Warnungen");
        }

        string? failureDialog = null;
        string? failureStatus = null;
        if (failures.Count > 0)
        {
            // P02: never write a silently incomplete mod pak
            var detail = string.Join(Environment.NewLine, failures.Take(12));
            if (failures.Count > 12)
                detail += Environment.NewLine + $"… und {failures.Count - 12} weitere";
            failureDialog = $"{failures.Count} Objekt(e) konnten nicht gepatcht werden:" +
                Environment.NewLine + Environment.NewLine + detail +
                Environment.NewLine + Environment.NewLine +
                "Trotzdem ein unvollständiges Mod-.pak exportieren?";
            failureStatus = $"export: {failures.Count} object(s) unpatched — proceeding by user request";
        }

        return new ExportIssueReport(warningLines, failureDialog, failureStatus);
    }
}
