using System.Collections.Generic;

namespace SoD2MapViewer;

public sealed record SessionRestore(
    string? LastGameDir,
    string? LastObjectFilter,
    string? LastMapFilter,
    string? LastMapPath,
    IReadOnlyList<string> SelectedNames,
    string? PrimarySelectedName);

internal static class SessionRestoreMapper
{
    public static SessionRestore From(SessionStateData session) => new(
        session.LastGameDir,
        session.LastObjectFilter,
        session.LastMapFilter,
        session.LastMapPath,
        session.SelectedNames != null ? new List<string>(session.SelectedNames) : new List<string>(),
        session.PrimarySelectedName);
}
