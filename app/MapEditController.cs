using System;
using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

public enum MapEditMode
{
    None,
    Move,
    Rotate,
    Scale,
}

/// <summary>
/// Shared editor state for all views. The 2D canvas and a future 3D viewport only send
/// commands and render the same MapObject instances; they never own a second model,
/// selection, undo stack or export state.
/// </summary>
public sealed class MapEditController
{
    public sealed class TransformState
    {
        public MapObject Object = null!;
        public float X, Y, Z;
        public float QX, QY, QZ, QW;
        public float SX, SY, SZ;
        public bool Deleted;

        public static TransformState From(MapObject o) => new()
        {
            Object = o,
            X = o.X, Y = o.Y, Z = o.Z,
            QX = o.QX, QY = o.QY, QZ = o.QZ, QW = o.QW,
            SX = o.SX, SY = o.SY, SZ = o.SZ,
            Deleted = o.Deleted,
        };

        public void Apply()
        {
            Object.X = X; Object.Y = Y; Object.Z = Z;
            Object.QX = QX; Object.QY = QY; Object.QZ = QZ; Object.QW = QW;
            Object.SX = SX; Object.SY = SY; Object.SZ = SZ;
            Object.Deleted = Deleted;
        }
    }

    public sealed class EditResult
    {
        public string Kind = "";
        public string Detail = "";
        public int Count;
    }

    /// <summary>
    /// A live transform gesture shared by any view. Preview mutates the same MapObject
    /// instances; Commit creates exactly one undo entry; Cancel restores the snapshot.
    /// </summary>
    public sealed class TransformSession
    {
        private readonly MapEditController _owner;
        private readonly List<TransformState> _before = new();
        private bool _completed;

        internal TransformSession(MapEditController owner) => _owner = owner;

        internal void Add(TransformState state) => _before.Add(state);
        internal int Count => _before.Count;

        public void Preview(Action<MapObject> mutate)
        {
            if (_completed) return;
            foreach (var state in _before)
                mutate(state.Object);
            _owner.RefreshFlags();
            _owner.RaiseState();
        }

        public EditResult? Commit(string kind, string detail)
        {
            if (_completed) return null;
            _completed = true;
            _owner._activeTransform = null;
            var items = _before.Select(b => (b, TransformState.From(b.Object))).ToList();
            return _owner.Commit(kind, detail, items);
        }

        public void Cancel()
        {
            if (_completed) return;
            _completed = true;
            _owner._activeTransform = null;
            foreach (var state in _before)
                state.Apply();
            _owner.RefreshFlags();
            _owner.RaiseState();
        }
    }

    private readonly Stack<IEditCommand> _undo = new();
    private readonly Stack<IEditCommand> _redo = new();
    private readonly Dictionary<MapObject, TransformState> _baseline = new(ReferenceEqualityComparer.Instance);
    private readonly HashSet<MapObject> _selection = new(ReferenceEqualityComparer.Instance);

    private MapModel? _model;
    private IReadOnlyList<MapObject> _visible = Array.Empty<MapObject>();
    private MapObject? _primary;
    private MapEditMode _mode;
    private int _snapCm;
    private bool _editingEnabled;
    private TransformSession? _activeTransform;

    public MapModel? Model => _model;
    public IReadOnlyList<MapObject> Visible => _visible;
    public MapEditMode Mode => _mode;
    public int SnapCm => _snapCm;
    public bool EditingEnabled => _editingEnabled;
    public bool CanUndo => _undo.Count > 0;
    public bool CanRedo => _redo.Count > 0;
    public int UndoDepth => _undo.Count;
    public int RedoDepth => _redo.Count;

    /// <summary>Selected objects, primary first, in visible-list order.</summary>
    public IReadOnlyList<MapObject> Selection
    {
        get
        {
            var result = new List<MapObject>(_selection.Count);
            if (_primary is not null && _selection.Contains(_primary))
                result.Add(_primary);
            foreach (var o in _visible)
                if (!result.Contains(o) && _selection.Contains(o))
                    result.Add(o);
            foreach (var o in _selection)
                if (!result.Contains(o))
                    result.Add(o);
            return result;
        }
    }

    public event Action<IReadOnlyList<MapObject>>? SelectionChanged;
    public event Action<MapEditMode>? ModeChanged;
    public event Action<int>? SnapChanged;
    public event Action<bool>? EditingChanged;
    public event Action<string, string>? History;
    public event Action? StateChanged;
    public event Action? UndoRedoChanged;
    public event Action<string, IReadOnlyList<MapObject>>? Undone;
    public event Action<string, IReadOnlyList<MapObject>>? Redone;

    public void SetModel(MapModel? model)
    {
        _activeTransform?.Cancel();
        _model = model;
        _baseline.Clear();
        _undo.Clear();
        _redo.Clear();
        _selection.Clear();
        _primary = null;
        if (model is not null)
            foreach (var o in model.Objects)
                _baseline[o] = TransformState.From(o);
        RaiseSelection();
        RaiseState();
        RaiseUndoRedo();
    }

    public void SetVisible(IReadOnlyList<MapObject> visible)
    {
        _visible = visible ?? Array.Empty<MapObject>();
        var allowed = new HashSet<MapObject>(_visible, ReferenceEqualityComparer.Instance);
        _selection.RemoveWhere(o => !allowed.Contains(o));
        if (_primary is not null && !_selection.Contains(_primary))
            _primary = _selection.FirstOrDefault();
        RaiseSelection();
    }

    public void SetSelection(IEnumerable<MapObject> objects, MapObject? primary = null)
    {
        var allowed = new HashSet<MapObject>(_visible, ReferenceEqualityComparer.Instance);
        _selection.Clear();
        foreach (var o in objects)
            if (o is not null && allowed.Contains(o))
                _selection.Add(o);
        _primary = primary is not null && _selection.Contains(primary) ? primary : _selection.FirstOrDefault();
        RaiseSelection();
    }

    public void ToggleSelection(MapObject obj, bool makePrimary = false)
    {
        if (!_visible.Contains(obj)) return;
        if (!_selection.Add(obj))
            _selection.Remove(obj);
        if (_selection.Count == 0)
            _primary = null;
        else if (makePrimary || !_selection.Contains(_primary!))
            _primary = obj;
        RaiseSelection();
    }

    public void ClearSelection()
    {
        if (_selection.Count == 0 && _primary is null) return;
        _selection.Clear();
        _primary = null;
        RaiseSelection();
    }

    public void SetMode(MapEditMode mode)
    {
        if (_mode == mode) return;
        _mode = mode;
        ModeChanged?.Invoke(_mode);
    }

    public void ToggleMode(MapEditMode mode) =>
        SetMode(_mode == mode ? MapEditMode.None : mode);

    public void SetSnapCm(int snapCm)
    {
        if (_snapCm == snapCm) return;
        _snapCm = snapCm;
        SnapChanged?.Invoke(_snapCm);
    }

    public void SetEditing(bool enabled)
    {
        if (_editingEnabled == enabled) return;
        _editingEnabled = enabled;
        EditingChanged?.Invoke(_editingEnabled);
    }

    public bool HasActiveTransform => _activeTransform is not null;

    public TransformSession? BeginTransform(IEnumerable<MapObject> objects)
    {
        _activeTransform?.Cancel();
        var session = new TransformSession(this);
        foreach (var o in objects.Distinct())
        {
            if (o is null || o.Deleted || !o.HasTransform) continue;
            session.Add(TransformState.From(o));
        }
        if (session.Count == 0) return null;
        _activeTransform = session;
        return session;
    }

    public void CancelActiveTransform() => _activeTransform?.Cancel();

    public EditResult CommitMove(IEnumerable<(MapObject Obj, float OldX, float OldY)> moves)
    {
        var items = new List<(TransformState Before, TransformState After)>();
        foreach (var m in moves)
        {
            if (m.Obj is null) continue;
            var before = TransformState.From(m.Obj);
            before.X = m.OldX;
            before.Y = m.OldY;
            items.Add((before, TransformState.From(m.Obj)));
        }
        var detail = items.Count == 1
            ? $"{items[0].After.Object.Name}  ({items[0].Before.X / 100:0.##}, {items[0].Before.Y / 100:0.##}) -> ({items[0].After.X / 100:0.##}, {items[0].After.Y / 100:0.##}) m"
            : $"{items.Count} Objekte zusammen verschoben";
        return Commit("move", detail, items);
    }

    public EditResult CommitRotate(MapObject obj, float oldX, float oldY, float oldZ, float oldW)
    {
        var before = TransformState.From(obj);
        before.QX = oldX; before.QY = oldY; before.QZ = oldZ; before.QW = oldW;
        var after = TransformState.From(obj);
        var oldYaw = MapTransformService.YawDegrees(oldX, oldY, oldZ, oldW);
        var newYaw = MapTransformService.YawDegrees(obj.QX, obj.QY, obj.QZ, obj.QW);
        return Commit("rotate", $"{obj.Name}  {oldYaw:0.#}° -> {newYaw:0.#}°",
            new[] { (before, after) });
    }

    public EditResult CommitScale(MapObject obj, float oldSX, float oldSY, float oldSZ)
    {
        var before = TransformState.From(obj);
        before.SX = oldSX; before.SY = oldSY; before.SZ = oldSZ;
        var after = TransformState.From(obj);
        return Commit("scale",
            $"{obj.Name}  ({oldSX:0.##},{oldSY:0.##},{oldSZ:0.##}) -> ({obj.SX:0.##},{obj.SY:0.##},{obj.SZ:0.##})",
            new[] { (before, after) });
    }

    public EditResult CommitHeight(IEnumerable<(MapObject Obj, float OldZ)> changes, float deltaCm)
    {
        var items = new List<(TransformState Before, TransformState After)>();
        foreach (var c in changes)
        {
            var before = TransformState.From(c.Obj);
            before.Z = c.OldZ;
            items.Add((before, TransformState.From(c.Obj)));
        }
        var sign = deltaCm >= 0 ? "+" : "";
        return Commit("height", $"{items.Count} Objekt(e) um {sign}{deltaCm / 100:0.###} m in Z", items);
    }

    public EditResult CommitDelete(IEnumerable<MapObject> objects)
    {
        var items = new List<(TransformState Before, TransformState After)>();
        foreach (var o in objects)
        {
            if (o is null || o.Deleted) continue;
            var before = TransformState.From(o);
            o.Deleted = true;
            items.Add((before, TransformState.From(o)));
        }
        var detail = items.Count == 1
            ? items[0].After.Object.Name
            : $"{items.Count} Objekt(e) gelöscht";
        return Commit("delete", detail, items);
    }

    public EditResult CommitAdd(IEnumerable<MapObject> objects)
    {
        var list = (objects ?? Enumerable.Empty<MapObject>()).Where(o => o is not null).Distinct().ToList();
        if (list.Count == 0) return new EditResult();
        foreach (var o in list) AddObjectToModel(o);
        var detail = list.Count == 1 ? list[0].Name : $"{list.Count} Objekt(e) hinzugefügt";
        var cmd = new ObjectLifecycleEditCommand { Kind = "add", Detail = detail, Objects = list, IsAdd = true };
        _undo.Push(cmd);
        _redo.Clear();
        RefreshFlags();
        History?.Invoke("add", detail);
        RaiseState();
        RaiseUndoRedo();
        return new EditResult { Kind = "add", Detail = detail, Count = list.Count };
    }

    public EditResult CommitRemove(IEnumerable<MapObject> objects)
    {
        if (_model is null) return new EditResult();
        var list = (objects ?? Enumerable.Empty<MapObject>())
            .Where(o => o is not null && _model.Objects.Contains(o))
            .Distinct()
            .ToList();
        if (list.Count == 0) return new EditResult();
        foreach (var o in list) RemoveObjectFromModel(o);
        var detail = list.Count == 1 ? list[0].Name : $"{list.Count} Objekt(e) entfernt";
        var cmd = new ObjectLifecycleEditCommand { Kind = "remove", Detail = detail, Objects = list, IsAdd = false };
        _undo.Push(cmd);
        _redo.Clear();
        RefreshFlags();
        History?.Invoke("remove", detail);
        RaiseState();
        RaiseUndoRedo();
        return new EditResult { Kind = "remove", Detail = detail, Count = list.Count };
    }

    internal void AddObjectToModel(MapObject o)
    {
        if (_model is null || o is null) return;
        if (!_model.Objects.Contains(o)) _model.Objects.Add(o);
        if (!_baseline.ContainsKey(o)) _baseline[o] = TransformState.From(o);
    }

    internal void RemoveObjectFromModel(MapObject o)
    {
        if (_model is null || o is null) return;
        _model.Objects.Remove(o);
        _baseline.Remove(o);
    }

    private EditResult Commit(string kind, string detail, IReadOnlyList<(TransformState Before, TransformState After)> items)
    {
        if (items.Count == 0) return new EditResult();
        _undo.Push(new TransformEditCommand { Kind = kind, Detail = detail, Items = items.ToList() });
        _redo.Clear();
        RefreshFlags();
        History?.Invoke(kind, detail);
        RaiseState();
        RaiseUndoRedo();
        return new EditResult { Kind = kind, Detail = detail, Count = items.Count };
    }

    /// <summary>Restores flags from current values against the last exported baseline.</summary>
    public void RefreshFlags()
    {
        if (_model is null) return;
        foreach (var o in _model.Objects)
        {
            if (!_baseline.TryGetValue(o, out var b))
            {
                o.Edited = o.EditedRotation = o.EditedScale = false;
                continue;
            }
            o.Edited = !MapTransformService.Same(o.X, b.X)
                       || !MapTransformService.Same(o.Y, b.Y)
                       || !MapTransformService.Same(o.Z, b.Z);
            o.EditedRotation = !MapTransformService.Same(o.QX, b.QX)
                               || !MapTransformService.Same(o.QY, b.QY)
                               || !MapTransformService.Same(o.QZ, b.QZ)
                               || !MapTransformService.Same(o.QW, b.QW);
            o.EditedScale = !MapTransformService.Same(o.SX, b.SX)
                            || !MapTransformService.Same(o.SY, b.SY)
                            || !MapTransformService.Same(o.SZ, b.SZ);
        }
    }

    public EditResult? Undo()
    {
        if (_undo.Count == 0) return null;
        var cmd = _undo.Pop();
        var objects = CommandObjects(cmd);
        cmd.ApplyBefore(this);
        _redo.Push(cmd);
        RefreshFlags();
        History?.Invoke("undo", cmd.Detail);
        RaiseState();
        RaiseUndoRedo();
        Undone?.Invoke(cmd.Kind, objects);
        return new EditResult { Kind = "undo", Detail = cmd.Detail, Count = cmd.Count };
    }

    public EditResult? Redo()
    {
        if (_redo.Count == 0) return null;
        var cmd = _redo.Pop();
        var objects = CommandObjects(cmd);
        cmd.ApplyAfter(this);
        _undo.Push(cmd);
        RefreshFlags();
        History?.Invoke("redo", cmd.Detail);
        RaiseState();
        RaiseUndoRedo();
        Redone?.Invoke(cmd.Kind, objects);
        return new EditResult { Kind = "redo", Detail = cmd.Detail, Count = cmd.Count };
    }

    private static IReadOnlyList<MapObject> CommandObjects(IEditCommand cmd)
    {
        if (cmd is TransformEditCommand t)
            return t.Items.Select(i => i.Before.Object).Distinct().ToList();
        if (cmd is ObjectLifecycleEditCommand l)
            return l.Objects.ToList();
        return Array.Empty<MapObject>();
    }

    /// <summary>
    /// Call only after a successful export: establishes the new save point.
    /// A deleted object stays deleted in the in-memory model, otherwise a later export
    /// from pristine map bytes would silently reintroduce it.
    /// </summary>
    public void SetExportBaseline()
    {
        _baseline.Clear();
        if (_model is null) return;
        foreach (var o in _model.Objects)
        {
            o.Edited = o.EditedRotation = o.EditedScale = false;
            _baseline[o] = TransformState.From(o);
        }
        RaiseState();
    }

    public int DirtyCount => _model?.Objects.Count(o =>
        o.Edited || o.EditedRotation || o.EditedScale
        || (_baseline.TryGetValue(o, out var b) && o.Deleted != b.Deleted)) ?? 0;

    private void RaiseSelection() => SelectionChanged?.Invoke(Selection);
    private void RaiseState() => StateChanged?.Invoke();
    private void RaiseUndoRedo() => UndoRedoChanged?.Invoke();
}
