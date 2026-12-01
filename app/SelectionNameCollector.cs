using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SoD2MapViewer;

/// <summary>Collects distinct display names from selected objects and checked map paths.</summary>
public static class SelectionNameCollector
{
    public static IReadOnlyList<string> Collect(
        IEnumerable<MapObject?> selectedObjects,
        IEnumerable<string> checkedMapPaths)
    {
        var names = new List<string>();
        foreach (var o in selectedObjects)
            if (o != null) names.Add(o.Name);
        foreach (var p in checkedMapPaths)
            if (p.Length > 0) names.Add(Path.GetFileName(p));
        return names.Distinct().ToList();
    }

    public static string ToClipboardText(IEnumerable<string> names)
        => string.Join(Environment.NewLine, names);
}
