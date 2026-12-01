using System;
using System.Collections.Generic;
using System.IO;
using CUE4Parse.FileProvider;

namespace SoD2MapViewer;

public sealed record TgcPatch(string Path, byte[] Data, List<TgcPatcher.MarkerMove> Markers, List<TgcPatcher.PositionShift> Shifts);

public sealed record TgcPatchResult(TgcPatch? Patch, string? Status);

public static class TgcPatchService
{
    public static TgcPatchResult Build(
        bool mapReady,
        string? mapPath,
        DefaultFileProvider? provider,
        Func<string, byte[]> readMapBytes,
        IReadOnlyList<MapObject> objects)
    {
        if (!mapReady || string.IsNullOrEmpty(mapPath) || provider == null) return new TgcPatchResult(null, null);
        var tgcPath = TgcPatcher.FindTgcPath(provider, mapPath);
        if (tgcPath == null) return new TgcPatchResult(null, null);

        var moves = new List<TgcPatcher.MoveGroup>();
        foreach (var o in objects)
        {
            if (!o.Edited || o.Deleted) continue;
            moves.Add(new TgcPatcher.MoveGroup(o.Name, o.X - o.OrigX, o.Y - o.OrigY, o.Z - o.OrigZ));
        }
        if (moves.Count == 0) return new TgcPatchResult(null, null);

        try
        {
            var root = TgcPatcher.Parse(readMapBytes(tgcPath));
            var tile = Path.GetFileNameWithoutExtension(mapPath);
            var markers = new List<TgcPatcher.MarkerMove>();
            var shifts = new List<TgcPatcher.PositionShift>();
            var moved = TgcPatcher.ShiftBuildings(root, tile, moves, markers, shifts);
            if (moved == 0) return new TgcPatchResult(null, null);
            return new TgcPatchResult(new TgcPatch(tgcPath, TgcPatcher.Serialize(root), markers, shifts), null);
        }
        catch (Exception e)
        {
            return new TgcPatchResult(null, $"tgc patch skipped: {e.Message}");
        }
    }
}
