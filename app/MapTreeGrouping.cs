using System;
using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

public sealed record MapTreeGroup(string Key, string Label, bool IsOther, IReadOnlyList<string> Maps);

public static class MapTreeGrouping
{
    public static IReadOnlyList<MapTreeGroup> Build(IReadOnlyList<string> allMapPaths, string? filter)
    {
        var f = filter?.Trim() ?? "";
        var filtered = allMapPaths
            .Where(m => f.Length == 0 || m.Contains(f, StringComparison.OrdinalIgnoreCase))
            .ToList();

        var groups = new Dictionary<string, (string label, List<string> maps, bool isOther)>(StringComparer.OrdinalIgnoreCase);
        foreach (var r in MapRegions.All)
            groups[r.Key] = (r.Display, new List<string>(), false);
        const string otherKey = "__other__";
        groups[otherKey] = ("Other", new List<string>(), true);

        foreach (var m in filtered)
        {
            var region = MapRegions.FromMapPath(m);
            var key = region?.Key ?? otherKey;
            if (!groups.TryGetValue(key, out var g))
                g = groups[otherKey];
            g.maps.Add(m);
        }

        var result = new List<MapTreeGroup>();
        foreach (var r in MapRegions.All)
        {
            if (!groups.TryGetValue(r.Key, out var g) || g.maps.Count == 0) continue;
            result.Add(new MapTreeGroup(r.Key, g.label, false, g.maps));
        }
        if (groups.TryGetValue(otherKey, out var other) && other.maps.Count > 0)
            result.Add(new MapTreeGroup(otherKey, other.label, true, other.maps));

        return result;
    }
}
