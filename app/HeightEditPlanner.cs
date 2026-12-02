using System;
using System.Collections.Generic;

namespace SoD2MapViewer;

public sealed record HeightEditChange(MapObject Obj, float OldZ);

public sealed record HeightEditPlan(IReadOnlyList<HeightEditChange> Changes, float DeltaCm, string Status);

/// <summary>
/// WinForms-free planning of a height edit: filters selection/deleted objects, follows
/// owner-linked actors once, records the old Z and applies the delta. The commit itself
/// (and the undo/dirty flags) stay in MainForm/the controller.
/// </summary>
public static class HeightEditPlanner
{
    public static HeightEditPlan Build(
        IReadOnlyList<int> selection,
        Func<int, IReadOnlyList<int>> ownerLinked,
        IReadOnlyList<MapObject> visible,
        float deltaCm)
    {
        if (Math.Abs(deltaCm) < 0.0001f)
            return new HeightEditPlan(
                Array.Empty<HeightEditChange>(), deltaCm, "height unchanged (delta 0)");

        var changes = new List<HeightEditChange>();
        var touched = new HashSet<int>(selection);
        foreach (var idx in selection)
        {
            if (idx < 0 || idx >= visible.Count) continue;
            var o = visible[idx];
            if (o.Deleted) continue;
            changes.Add(new HeightEditChange(o, o.Z));
            o.Z += deltaCm;
            foreach (var li in ownerLinked(idx))
            {
                if (li < 0 || li >= visible.Count) continue;
                if (!touched.Add(li)) continue;
                var lo = visible[li];
                if (lo.Deleted) continue;
                changes.Add(new HeightEditChange(lo, lo.Z));
                lo.Z += deltaCm;
            }
        }
        if (changes.Count == 0)
            return new HeightEditPlan(changes, deltaCm, "no editable objects in selection");

        return new HeightEditPlan(changes, deltaCm, "");
    }
}
