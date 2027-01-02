namespace SoD2MapViewer;

public sealed partial class MainForm
{
    private void ApplyEditJournalToCurrentMap()
    {
        if (_map == null)
        {
            MessageBox.Show(this, "Load a map first.", "Edit-Journal", MessageBoxButtons.OK, MessageBoxIcon.Information);
            return;
        }
        var result = EditJournal.Apply(_map, EditJournal.EntriesFor(_map.Path));
        if (result.Applied > 0) MarkCurrentMapModified();
        ApplyFilter();
        _canvas.Invalidate();
        _viewport.Invalidate();
        SetStatus($"Edit-Journal: {result.Applied} angewendet, {result.Skipped} übersprungen.");
    }

    private void OnEditUndone(string kind, IReadOnlyList<MapObject> objects)
    {
        if (_map == null || objects.Count == 0) return;
        var journalKind = kind switch
        {
            "rotate" => "rotate",
            "scale" => "scale",
            "delete" => "delete",
            _ => "move",
        };
        if (kind is "add" or "remove") return;
        var path = _map.Path;
        var journal = EditJournal.Load(EditJournal.DefaultPath());
        var before = journal.Entries.Count;
        journal.Entries.RemoveAll(e =>
            string.Equals(e.MapPath, path, StringComparison.OrdinalIgnoreCase)
            && e.Kind == journalKind
            && objects.Any(o => string.Equals(o.Name, e.ObjectName, StringComparison.Ordinal)));
        if (journal.Entries.Count != before)
            EditJournal.Save(EditJournal.DefaultPath(), journal);
    }
    private void CanvasObjectMoved(int idx, float oldX, float oldY)
    {
        if (!IsVisibleIndex(idx)) return;
        var result = _controller.CommitMove(new[] { (_visible[idx], oldX, oldY) });
        MarkCurrentMapModified();
        SetStatus(EditStatusFormatter.Moved(result.Detail, _controller.UndoDepth));
    }

    private void CanvasObjectsMovedTogether(IReadOnlyList<(int Idx, float OldX, float OldY)> moves)
    {
        var changes = moves.Where(m => IsVisibleIndex(m.Idx))
            .Select(m => (_visible[m.Idx], m.OldX, m.OldY))
            .ToList();
        var result = _controller.CommitMove(changes);
        if (result.Count == 0) return;
        MarkCurrentMapModified();
        SetStatus(EditStatusFormatter.MovedTogether(result.Count, _controller.UndoDepth));
    }

    private void CanvasObjectRotated(int idx, float oldQX, float oldQY, float oldQZ, float oldQW)
    {
        if (!IsVisibleIndex(idx)) return;
        var result = _controller.CommitRotate(_visible[idx], oldQX, oldQY, oldQZ, oldQW);
        MarkCurrentMapModified();
        SetStatus(EditStatusFormatter.Rotated(result.Detail, _controller.UndoDepth));
    }

    private void CanvasObjectScaled(int idx, float oldSX, float oldSY, float oldSZ)
    {
        if (!IsVisibleIndex(idx)) return;
        var result = _controller.CommitScale(_visible[idx], oldSX, oldSY, oldSZ);
        MarkCurrentMapModified();
        SetStatus(EditStatusFormatter.Scaled(result.Detail, _controller.UndoDepth));
    }

    private void CanvasObjectDeleted(int idx)
    {
        if (!IsVisibleIndex(idx)) return;
        var result = _controller.CommitDelete(new[] { _visible[idx] });
        MarkCurrentMapModified();
        SetStatus(EditStatusFormatter.Deleted(result.Detail, _controller.UndoDepth));
    }

    private void CanvasObjectsDeleted(IReadOnlyList<int> idxs)
    {
        var objects = idxs.Where(IsVisibleIndex).Select(i => _visible[i]).ToList();
        var result = _controller.CommitDelete(objects);
        if (result.Count == 0) return;
        MarkCurrentMapModified();
        SetStatus(EditStatusFormatter.DeletedSelection(result.Count, _controller.UndoDepth));
    }

    /// <summary>
    /// Adds offset copies of the given objects to the editor model (undoable).
    /// Kept in the session only: the pak exporter patches existing exports, so copies
    /// have no export to write to and are never persisted.
    /// </summary>
    private void CanvasDuplicateRequested(IReadOnlyList<int> idxs)
    {
        var sources = idxs.Where(IsVisibleIndex).Select(i => _visible[i]).ToList();
        if (sources.Count == 0) return;
        var copies = sources.Select(CloneOffset).ToList();
        var result = _controller.CommitAdd(copies);
        if (result.Count == 0) return;
        _controller.SetSelection(copies, copies[0]);
        SetStatus($"dupliziert: {result.Count} Kopie(n) verschoben um 1 m - nur in dieser Sitzung (nicht exportierbar). Undo: Strg+Z");
    }

    /// <summary>Removes the given objects from the editor model (undoable, session only).</summary>
    private void CanvasRemoveRequested(IReadOnlyList<int> idxs)
    {
        var objects = idxs.Where(IsVisibleIndex).Select(i => _visible[i]).ToList();
        if (objects.Count == 0) return;
        var result = _controller.CommitRemove(objects);
        if (result.Count == 0) return;
        SetStatus($"entfernt: {result.Count} Objekt(e) aus dem Modell - nur in dieser Sitzung. Undo: Strg+Z");
    }

    private static MapObject CloneOffset(MapObject src)
    {
        var copy = new MapObject
        {
            Name = src.Name + "_copy",
            ClassName = src.ClassName,
            ComponentClass = src.ComponentClass,
            MeshPath = src.MeshPath,
            Owner = src.Owner,
            X = src.X + 100f, // 1 m offset so the copy is visible next to the original
            Y = src.Y,
            Z = src.Z,
            QX = src.QX,
            QY = src.QY,
            QZ = src.QZ,
            QW = src.QW,
            SX = src.SX,
            SY = src.SY,
            SZ = src.SZ,
            HasTransform = src.HasTransform,
            // No pak export backs a copy: it cannot be patched or exported.
            ExportIndex = -1,
            ComponentExportIndex = -1,
        };
        // Baseline == current values: the copy starts unedited (it is not an export candidate).
        copy.OrigX = copy.X;
        copy.OrigY = copy.Y;
        copy.OrigZ = copy.Z;
        copy.OrigQX = copy.QX;
        copy.OrigQY = copy.QY;
        copy.OrigQZ = copy.QZ;
        copy.OrigQW = copy.QW;
        copy.OrigSX = copy.SX;
        copy.OrigSY = copy.SY;
        copy.OrigSZ = copy.SZ;
        return copy;
    }
}
