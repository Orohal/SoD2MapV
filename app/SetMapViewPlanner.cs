namespace SoD2MapViewer;

public sealed record BgMapInfo(bool HasBg, float WorldX0, float WorldX1, float WorldY0, float WorldY1);

public sealed record SetMapViewPlan(
    string BackgroundInfo,
    int? PendingSiteSelectIndex,
    string Status);

/// <summary>
/// WinForms-free planning for SetMap: background info, pending site selection,
/// and status string. UI assignments remain in MainForm.
/// </summary>
public static class SetMapViewPlanner
{
    public static SetMapViewPlan Plan(
        MapModel model,
        MapRegion bgRegion,
        string bgAsset,
        int pendingSiteIndex,
        int siteCount,
        BgMapInfo bgMap)
    {
        var backgroundInfo = $"Hintergrund: {bgRegion.Display} | Asset: {bgAsset} | Verankerung: automatisch (Tile-Offset)";
        int? selectIndex = pendingSiteIndex >= 0 && pendingSiteIndex < siteCount ? pendingSiteIndex : null;

        var statusInput = new MapStatusInput(
            model.Path,
            model.TotalExports,
            model.Objects.Count,
            model.FailedExports,
            model.LoadMs,
            bgRegion.Display,
            bgAsset,
            model.HasWorldTileOffset,
            model.WorldTileOffsetX,
            model.WorldTileOffsetY,
            bgMap.HasBg,
            bgMap.WorldX0, bgMap.WorldX1, bgMap.WorldY0, bgMap.WorldY1,
            model.Error);
        var status = MapStatusBuilder.Build(statusInput);

        return new SetMapViewPlan(backgroundInfo, selectIndex, status);
    }
}
