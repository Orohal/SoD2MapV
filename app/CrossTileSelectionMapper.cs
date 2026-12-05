using System;
using System.Collections.Generic;

namespace SoD2MapViewer;

public sealed record CrossTileObjectRef(string TilePath, string ObjectName, int ExportIndex, int ComponentExportIndex);
public sealed record CrossTileSelection(IReadOnlyList<MapObject> Objects, MapObject? Primary);

public static class CrossTileSelectionMapper
{
    public static IReadOnlyList<CrossTileObjectRef> ToRefs(
        IReadOnlyList<MapObject> selected, Func<MapObject, string> tilePathOf)
    {
        var result = new List<CrossTileObjectRef>();
        if (selected == null || tilePathOf == null)
            return result;

        foreach (var obj in selected)
        {
            if (obj == null)
                continue;

            var tilePath = tilePathOf(obj);
            if (string.IsNullOrEmpty(tilePath))
                tilePath = string.Empty;

            result.Add(new CrossTileObjectRef(tilePath, obj.Name ?? string.Empty, obj.ExportIndex, obj.ComponentExportIndex));
        }

        return result;
    }

    public static CrossTileSelection ToSelection(
        IReadOnlyList<CrossTileObjectRef> refs,
        IReadOnlyDictionary<string, IReadOnlyList<MapObject>> objectsByTile)
    {
        var selected = new List<MapObject>();
        MapObject? primary = null;

        if (refs == null || objectsByTile == null)
            return new CrossTileSelection(selected, primary);

        foreach (var reference in refs)
        {
            if (reference == null)
                continue;
            if (!objectsByTile.TryGetValue(reference.TilePath ?? string.Empty, out var tileObjects) || tileObjects == null)
                continue;

            MapObject? match = null;
            if (reference.ExportIndex >= 0 && reference.ComponentExportIndex >= 0)
            {
                foreach (var obj in tileObjects)
                {
                    if (obj == null)
                        continue;
                    if (obj.ExportIndex == reference.ExportIndex
                        && obj.ComponentExportIndex == reference.ComponentExportIndex)
                    {
                        match = obj;
                        break;
                    }
                }
            }

            if (match == null)
            {
                foreach (var obj in tileObjects)
                {
                    if (obj == null)
                        continue;
                    if (string.Equals(obj.Name, reference.ObjectName, StringComparison.OrdinalIgnoreCase))
                    {
                        match = obj;
                        break;
                    }
                }
            }

            if (match == null)
                continue;

            selected.Add(match);
            primary ??= match;
        }

        return new CrossTileSelection(selected, primary);
    }
}
