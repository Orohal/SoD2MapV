using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

public sealed record SelectionIndexResult(IReadOnlyList<int> Indices, int? PrimaryIndex);

/// <summary>
/// WinForms-free index mapping for selection sync: controller objects -> visible indices and
/// grid row DTOs -> objects/primary. Reentrancy guards, canvas/grid mutation, scrolling and
/// session saving stay in MainForm.
/// </summary>
public static class SelectionIndexMapper
{
    /// <summary>Maps selected objects to visible indices, skipping objects that are not visible.
    /// The primary is the first surviving index (indices[0] in the old MainForm code).</summary>
    public static SelectionIndexResult FromObjects(
        IReadOnlyList<MapObject> selected,
        IReadOnlyList<MapObject> visible)
    {
        var indices = new List<int>(selected.Count);
        foreach (var o in selected)
        {
            // Same as the old List<MapObject>.IndexOf(o): MapObject has no Equals
            // override, so EqualityComparer<T>.Default means reference identity.
            var idx = -1;
            for (var i = 0; i < visible.Count; i++)
            {
                if (!ReferenceEquals(visible[i], o)) continue;
                idx = i;
                break;
            }
            if (idx >= 0) indices.Add(idx);
        }
        return new SelectionIndexResult(indices, indices.Count > 0 ? indices[0] : null);
    }

    /// <summary>Maps already-DTO'd grid rows to objects and picks the primary. Rows outside the
    /// visible range (and rows without an object) are skipped defensively; the CurrentRow
    /// condition is kept 1:1 with MainForm (only the upper bound was checked there).</summary>
    public static (IReadOnlyList<MapObject> Selected, MapObject? Primary) FromGrid(
        IReadOnlyList<(int Index, MapObject? Obj)> rows,
        (int Index, MapObject? Obj)? currentRow,
        IReadOnlyList<MapObject> visible)
    {
        var selected = new List<MapObject>(rows.Count);
        foreach (var row in rows)
        {
            if (row.Index < 0 || row.Index >= visible.Count) continue;
            if (row.Obj is not { } obj) continue;
            selected.Add(obj);
        }

        var primary = currentRow is { } current && current.Index < visible.Count
            ? current.Obj
            : selected.FirstOrDefault();
        return (selected, primary);
    }
}
