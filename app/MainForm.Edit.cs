namespace SoD2MapViewer;

public sealed partial class MainForm
{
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
}
