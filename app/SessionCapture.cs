using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

public sealed record SessionCapture(
    string? GameDir,
    string? ObjectFilter,
    string? MapFilter,
    IReadOnlyList<string> ModifiedMaps,
    int? BottomSplitHeight,
    int? FavSplitDistance,
    string? MapPath,
    IReadOnlyList<string> SelectedNames,
    string? PrimarySelectedName,
    string? LastPlayerSavePath = null);

internal static class SessionCaptureMapper
{
    public static void Apply(SessionStateData session, SessionCapture capture)
    {
        session.LastGameDir = capture.GameDir;
        session.LastObjectFilter = capture.ObjectFilter;
        session.LastMapFilter = capture.MapFilter;
        session.ModifiedMaps = capture.ModifiedMaps.ToList();
        if (capture.BottomSplitHeight.HasValue)
            session.BottomSplitHeight = capture.BottomSplitHeight.Value;
        if (capture.FavSplitDistance.HasValue)
            session.FavSplitDistance = capture.FavSplitDistance.Value;
        if (capture.MapPath != null)
            session.LastMapPath = capture.MapPath;
        session.LastPlayerSavePath = capture.LastPlayerSavePath;
        session.SelectedNames = capture.SelectedNames.ToList();
        session.PrimarySelectedName = capture.PrimarySelectedName;
    }
}
