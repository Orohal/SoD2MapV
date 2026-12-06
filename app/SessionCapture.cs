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
    string? LastPlayerSavePath = null,
    int? OuterSplitRatio = null,
    int? LeftColumnSplitRatio = null,
    int? ViewSplitRatio = null,
    bool? ShowMaps = null,
    bool? ShowObjectList = null,
    bool? ShowLegend = null,
    bool? View3D = null);

internal static class SessionCaptureMapper
{
    private static int ClampPercent(int value) => Math.Clamp(value, 0, 100);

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
        if (capture.OuterSplitRatio.HasValue)
            session.OuterSplitRatio = ClampPercent(capture.OuterSplitRatio.Value);
        if (capture.LeftColumnSplitRatio.HasValue)
            session.LeftColumnSplitRatio = ClampPercent(capture.LeftColumnSplitRatio.Value);
        if (capture.ViewSplitRatio.HasValue)
            session.ViewSplitRatio = ClampPercent(capture.ViewSplitRatio.Value);
        if (capture.ShowMaps.HasValue)
            session.ShowMaps = capture.ShowMaps.Value;
        if (capture.ShowObjectList.HasValue)
            session.ShowObjectList = capture.ShowObjectList.Value;
        if (capture.ShowLegend.HasValue)
            session.ShowLegend = capture.ShowLegend.Value;
        if (capture.View3D.HasValue)
            session.View3D = capture.View3D.Value;
    }
}