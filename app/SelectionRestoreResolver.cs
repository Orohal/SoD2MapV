using System;
using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

public sealed record SelectionRestoreResult(IReadOnlyList<MapObject> Objects, MapObject? Primary, bool Found);

/// <summary>
/// WinForms-free matching for a pending selection restore: names (case-insensitive) plus the
/// optional primary name are resolved against the currently visible objects, in visible order.
/// </summary>
public static class SelectionRestoreResolver
{
    public static SelectionRestoreResult Resolve(
        IReadOnlyList<string> names, string? primaryName, IReadOnlyList<MapObject> visible)
    {
        var idxs = new List<int>();
        for (var i = 0; i < visible.Count; i++)
        {
            if (names.Contains(visible[i].Name, StringComparer.OrdinalIgnoreCase) ||
                (!string.IsNullOrEmpty(primaryName) &&
                 string.Equals(visible[i].Name, primaryName, StringComparison.OrdinalIgnoreCase)))
            {
                idxs.Add(i);
            }
        }
        if (idxs.Count == 0)
            return new SelectionRestoreResult(Array.Empty<MapObject>(), null, false);

        // Kept 1:1 with the old MainForm code: FirstOrDefault over int returns 0 when the
        // primary name is not among the matched indices, so visible[0] becomes primary.
        var primaryIdx = -1;
        if (!string.IsNullOrEmpty(primaryName))
            primaryIdx = idxs.FirstOrDefault(i =>
                string.Equals(visible[i].Name, primaryName, StringComparison.OrdinalIgnoreCase));
        if (primaryIdx < 0) primaryIdx = idxs[0];

        return new SelectionRestoreResult(
            idxs.Select(i => visible[i]).ToList(), visible[primaryIdx], true);
    }
}
