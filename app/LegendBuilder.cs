using System;
using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

public sealed record LegendGroup(string Category, int Count);

/// <summary>Builds the category groups shown in the legend (no WinForms dependencies).</summary>
public static class LegendBuilder
{
    public static IReadOnlyList<LegendGroup> Build(IReadOnlyList<MapObject> objects)
    {
        if (objects.Count == 0) return Array.Empty<LegendGroup>();
        return objects
            .GroupBy(o => ClassCategory.From(o.ClassName))
            .Select(w => new LegendGroup(w.Key, w.Count()))
            .OrderByDescending(t => t.Count)
            .ToList();
    }
}
