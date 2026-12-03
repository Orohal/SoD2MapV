namespace SoD2MapViewer;

/// <summary>
/// WinForms-free formatting for edit action status strings. UI updates remain in MainForm.
/// </summary>
public static class EditStatusFormatter
{
    public static string NothingToUndo() => "nothing to undo";
    public static string NothingToRedo() => "nothing to redo";

    public static string Moved(string detail, int undoDepth)
        => $"moved {detail}   |   undo: {undoDepth}  (Ctrl+Z)";

    public static string MovedTogether(int count, int undoDepth)
        => $"moved {count} objects together   |   undo: {undoDepth}  (Ctrl+Z)";

    public static string Rotated(string detail, int undoDepth)
        => $"rotated {detail}   |   undo: {undoDepth}  (Ctrl+Z)";

    public static string Scaled(string detail, int undoDepth)
        => $"scaled {detail}   |   undo: {undoDepth}  (Ctrl+Z)";

    public static string Deleted(string detail, int undoDepth)
        => $"deleted {detail} (component data will be zeroed on export)   |   undo: {undoDepth}  (Ctrl+Z)";

    public static string DeletedSelection(int count, int undoDepth)
        => $"deleted {count} objects (selection)   |   undo: {undoDepth}  (Ctrl+Z)";

    public static string HeightAdjusted(int count, float dzCm, float dzM, int undoDepth)
    {
        var sign = dzCm >= 0 ? "+" : "";
        return $"height adjusted: {count} object(s) by {sign}{dzM:0.###} m   |   undo: {undoDepth}  (Ctrl+Z)";
    }

    public static string Undo(int count, int undoDepth, int redoDepth)
        => $"undo: {count} object(s) restored   |   undo: {undoDepth}, redo: {redoDepth}  (Ctrl+Y)";

    public static string Redo(int count, int undoDepth, int redoDepth)
        => $"redo: {count} object(s) reapplied   |   undo: {undoDepth}, redo: {redoDepth}";
}
