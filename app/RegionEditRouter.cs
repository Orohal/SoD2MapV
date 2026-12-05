using System;
using System.Collections.Generic;

namespace SoD2MapViewer;

public enum EditRouteKind { Editable, NeedsSourceTileLoad, Blocked }

public sealed record EditRoute(
    EditRouteKind Kind,
    string TilePath,
    string TileName,
    MapObject Object,
    CrossTileObjectRef Ref,
    string Message);

public sealed record EditRoutePlan(
    IReadOnlyList<EditRoute> Routes,
    IReadOnlyList<string> Warnings);

public static class RegionEditRouter
{
    public static EditRoutePlan Build(
        RegionCompositePlan? composite,
        IReadOnlyDictionary<string, IReadOnlyList<MapObject>>? objectsByTile,
        bool sourceTileLoaded)
    {
        var routes = new List<EditRoute>();
        var warnings = new List<string>();

        if (composite?.Objects == null || objectsByTile == null)
            return new EditRoutePlan(routes, warnings);

        var views = composite.Objects;
        for (var i = 0; i < views.Count; i++)
        {
            var view = views[i];
            if (view == null || !view.Selected)
                continue;

            var obj = view.Object;
            if (obj == null)
                continue;

            var tilePath = view.TilePath ?? string.Empty;
            var tileName = view.TileName ?? string.Empty;
            var objName = obj.Name ?? string.Empty;
            var reference = new CrossTileObjectRef(tilePath, objName, obj.ExportIndex, obj.ComponentExportIndex);

            if (obj.Deleted)
            {
                routes.Add(new EditRoute(EditRouteKind.Blocked, tilePath, tileName, obj, reference,
                    "deleted object cannot be edited"));
                continue;
            }

            var hasSource = objectsByTile.ContainsKey(tilePath);
            if (!hasSource)
                warnings.Add("source tile missing: " + tilePath);

            if (!hasSource || !sourceTileLoaded)
            {
                routes.Add(new EditRoute(EditRouteKind.NeedsSourceTileLoad, tilePath, tileName, obj, reference,
                    $"load source tile {tileName} to edit {objName}"));
                continue;
            }

            routes.Add(new EditRoute(EditRouteKind.Editable, tilePath, tileName, obj, reference,
                $"edit: {objName} @ {tileName}"));
        }

        return new EditRoutePlan(routes, warnings);
    }
}
