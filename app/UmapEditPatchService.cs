using System;
using System.Collections.Generic;

namespace SoD2MapViewer;

public sealed record UmapEditPatchResult(
    int Carried,
    IReadOnlyList<string> Failures,
    IReadOnlyList<string> Warnings);

public static class UmapEditPatchService
{
    public static UmapEditPatchResult ApplyEdits(
        byte[] data,
        IReadOnlyList<MapObject> edited,
        IReadOnlyList<MapObject> allObjects)
    {
        var failures = new List<string>();
        var warnings = new List<string>();

        // name -> object map for owner-frame conversion: child actors nested under a (rotated)
        // building prefab store transforms relative to it - see UmapPatcher.OwnerLocalLocation.
        var owners = new Dictionary<string, MapObject>(StringComparer.Ordinal);
        foreach (var p in allObjects)
            if (!string.IsNullOrEmpty(p.Name) && p.HasTransform && !owners.ContainsKey(p.Name))
                owners[p.Name] = p;
        var carried = 0;

        foreach (var o in edited)
        {
            if (o.Deleted)
            {
                var r = UmapPatcher.PatchHideFarAway(data, o, o.OrigX, o.OrigY, UmapPatcher.DeleteFarAwayCm);
                if (r.Error.Length > 0) failures.Add($"{o.Name}: delete/hide: {r.Error}");
                if (r.Warning.Length > 0) warnings.Add($"{o.Name}: delete/hide: {r.Warning}");
                continue;
            }
            if (o.Edited)
            {
                var (lx, ly, lz) = UmapPatcher.OwnerLocalLocation(o, owners);
                if (lx == o.OrigX && ly == o.OrigY && lz == o.OrigZ && (o.X != o.OrigX || o.Y != o.OrigY || o.Z != o.OrigZ))
                    carried++;
                var r = UmapPatcher.PatchLocation(data, o, lx, ly, lz);
                if (r.Error.Length > 0) failures.Add($"{o.Name}: move: {r.Error}");
                if (r.Warning.Length > 0) warnings.Add($"{o.Name}: move: {r.Warning}");
            }
            if (o.EditedRotation)
            {
                var r = UmapPatcher.PatchRotation(data, o, o.QX, o.QY, o.QZ, o.QW);
                if (r.Error.Length > 0) failures.Add($"{o.Name}: rotate: {r.Error}");
                if (r.Warning.Length > 0) warnings.Add($"{o.Name}: rotate: {r.Warning}");
            }
            if (o.EditedScale)
            {
                var r = UmapPatcher.PatchScale(data, o, o.SX, o.SY, o.SZ);
                if (r.Error.Length > 0) failures.Add($"{o.Name}: scale: {r.Error}");
                if (r.Warning.Length > 0) warnings.Add($"{o.Name}: scale: {r.Warning}");
            }
        }

        return new UmapEditPatchResult(carried, failures, warnings);
    }
}
