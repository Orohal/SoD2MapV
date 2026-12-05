using System;
using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

/// <summary>
/// Common contract for every undoable edit command. The controller stores
/// <see cref="IEditCommand"/> instances on its undo/redo stacks and dispatches
/// Undo/Redo through <see cref="ApplyBefore"/>/<see cref="ApplyAfter"/>; stack
/// management, history logging and event raising stay in the controller.
/// </summary>
public interface IEditCommand
{
    string Kind { get; }
    string Detail { get; }
    int Count { get; }
    /// <summary>Apply the pre-edit state (used by Undo).</summary>
    void ApplyBefore(MapEditController controller);
    /// <summary>Apply the post-edit state (used by Redo and on commit).</summary>
    void ApplyAfter(MapEditController controller);
}

/// <summary>
/// Transform edit: one or more objects whose position/rotation/scale/deleted flag
/// changed. Before/After snapshots are stored per object.
/// </summary>
public sealed class TransformEditCommand : IEditCommand
{
    public string Kind { get; init; } = "";
    public string Detail { get; init; } = "";
    public List<(MapEditController.TransformState Before, MapEditController.TransformState After)> Items { get; init; } = new();
    public int Count => Items.Count;

    public void ApplyBefore(MapEditController controller)
    {
        foreach (var item in Items) item.Before.Apply();
    }

    public void ApplyAfter(MapEditController controller)
    {
        foreach (var item in Items) item.After.Apply();
    }
}

/// <summary>
/// Object lifecycle edit: objects were added to (or removed from) the model.
/// <see cref="IsAdd"/> describes the committed direction (redo = add when true).
/// </summary>
public sealed class ObjectLifecycleEditCommand : IEditCommand
{
    public string Kind { get; init; } = "";
    public string Detail { get; init; } = "";
    public List<MapObject> Objects { get; init; } = new();
    public bool IsAdd { get; init; }
    public int Count => Objects.Count;

    public void ApplyBefore(MapEditController controller)
    {
        // undo = reverse of the committed direction
        if (IsAdd)
            foreach (var o in Objects) controller.RemoveObjectFromModel(o);
        else
            foreach (var o in Objects) controller.AddObjectToModel(o);
    }

    public void ApplyAfter(MapEditController controller)
    {
        if (IsAdd)
            foreach (var o in Objects) controller.AddObjectToModel(o);
        else
            foreach (var o in Objects) controller.RemoveObjectFromModel(o);
    }
}
