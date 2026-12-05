using System.Collections.Generic;

namespace SoD2MapViewer;

public sealed record SessionRestore(
    string? LastGameDir,
    string? LastObjectFilter,
    string? LastMapFilter,
    string? LastMapPath,
    IReadOnlyList<string> SelectedNames,
    string? PrimarySelectedName,
    string? LastPlayerSavePath = null);

internal static class SessionRestoreMapper
{
    public static SessionRestore From(SessionStateData session) => new(
        session.LastGameDir,
        session.LastObjectFilter,
        session.LastMapFilter,
        session.LastMapPath,
        session.SelectedNames != null ? new List<string>(session.SelectedNames) : new List<string>(),
        session.PrimarySelectedName,
        session.LastPlayerSavePath);
}

/// <summary>Bundles the values read once at startup for filters, game dir, modified maps and history.</summary>
public sealed record SessionRestorePlan(
    string? ObjectFilter,
    string? MapFilter,
    string? GameDir,
    IReadOnlyList<string> ModifiedMaps,
    IReadOnlyList<string> History);

internal static class SessionRestorePlanner
{
    public static SessionRestorePlan Create(SessionStateData session) => new(
        session.LastObjectFilter,
        session.LastMapFilter,
        session.LastGameDir,
        session.ModifiedMaps != null ? new List<string>(session.ModifiedMaps) : new List<string>(),
        session.History != null ? new List<string>(session.History) : new List<string>());
}
