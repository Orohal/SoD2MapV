using System;
using System.Collections.Generic;

namespace SoD2MapViewer;

public sealed record RegionDisplayPlan(
    IReadOnlyList<CompositeObjectView> Objects,
    IReadOnlyDictionary<string, IReadOnlyList<MapObject>> ObjectsByTile,
    IReadOnlyList<string> Warnings);

public static class RegionDisplayPlanner
{
    public static RegionDisplayPlan Build(RegionCompositePlan? composite)
    {
        if (composite == null)
            return new RegionDisplayPlan(Array.Empty<CompositeObjectView>(), new Dictionary<string, IReadOnlyList<MapObject>>(StringComparer.OrdinalIgnoreCase), Array.Empty<string>());

        var objects = composite.Objects ?? Array.Empty<CompositeObjectView>();
        var warnings = composite.Warnings != null ? new List<string>(composite.Warnings) : new List<string>();

        var dict = new Dictionary<string, List<MapObject>>(StringComparer.OrdinalIgnoreCase);
        var order = new List<string>();
        foreach (var view in objects)
        {
            if (view == null) continue;
            var key = view.TilePath ?? string.Empty;
            if (!dict.TryGetValue(key, out var list))
            {
                list = new List<MapObject>();
                dict[key] = list;
                order.Add(key);
            }
            if (view.Object != null)
                list.Add(view.Object);
        }

        var result = new Dictionary<string, IReadOnlyList<MapObject>>(StringComparer.OrdinalIgnoreCase);
        foreach (var key in order)
        {
            result[key] = dict[key];
        }

        return new RegionDisplayPlan(objects, result, warnings);
    }

    /// <summary>
    /// Pure position mapper for region display: returns the world-space position
    /// that must be used for drawing/hit-testing in region mode. No mutation/rounding.
    /// </summary>
    public static (float X, float Y) DisplayPosition(CompositeObjectView? view)
    {
        if (view == null) return (0f, 0f);
        return (view.WorldX, view.WorldY);
    }
}