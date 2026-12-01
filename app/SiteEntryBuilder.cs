using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SoD2MapViewer;

public sealed record SiteEntry(string Label, int Index, string Tile);

/// <summary>Builds the site-dropdown entries for the currently loaded tile (SetMap path).</summary>
public static class SiteEntryBuilder
{
    public static IReadOnlyList<SiteEntry> BuildForTile(
        IReadOnlyList<TgcPatcher.SiteBox> sites,
        IReadOnlyList<MapObject> objects,
        string currentTile,
        float worldOffsetX,
        float worldOffsetY)
    {
        float minX = float.MaxValue, maxX = float.MinValue, minY = float.MaxValue, maxY = float.MinValue;
        foreach (var o in objects)
            if (o.HasTransform)
            {
                if (o.X < minX) minX = o.X; if (o.X > maxX) maxX = o.X;
                if (o.Y < minY) minY = o.Y; if (o.Y > maxY) maxY = o.Y;
            }
        const float margin = 20000f; // 200 m
        var entries = new List<(string Label, int Index, string Tile)>();
        for (int i = 0; i < sites.Count; i++)
        {
            var s = sites[i];
            // only sites of the currently loaded tile (region tgc covers many tiles)
            if (!string.IsNullOrEmpty(s.Tile) && !string.Equals(s.Tile, currentTile, StringComparison.OrdinalIgnoreCase)) continue;
            var lx = s.X - worldOffsetX;
            var ly = s.Y - worldOffsetY;
            if (minX != float.MaxValue &&
                (lx < minX - margin || lx > maxX + margin || ly < minY - margin || ly > maxY + margin))
                continue;
            // zoom-independent containment (same rotation convention as MapCanvas.InSiteBoxScreen)
            int count = 0;
            double rad = s.Yaw * Math.PI / 180.0;
            double cos = Math.Cos(rad), sin = Math.Sin(rad);
            foreach (var o in objects)
            {
                if (!o.HasTransform || o.Deleted) continue;
                float dx = o.X - lx, dy = o.Y - ly;
                double qx = dx * cos - dy * sin;
                double qy = dx * sin + dy * cos;
                if (Math.Abs(qx) <= s.ExtentX && Math.Abs(qy) <= s.ExtentY) count++;
            }
            if (count == 0) continue; // empty box (e.g. tgc/map state mismatch) — not selectable
            var label = MapDisplayHelpers.SiteLabelCore(s) + $"  {count} obj";
            entries.Add((label, i, ""));
        }
        MapDisplayHelpers.SortSiteEntries(entries);
        var result = new List<SiteEntry>(entries.Count);
        foreach (var en in entries) result.Add(new SiteEntry(en.Label, en.Index, en.Tile));
        return result;
    }

    /// <summary>Builds the site-dropdown entries for a whole region (all tiles of its tgc).</summary>
    public static IReadOnlyList<SiteEntry> BuildForRegion(
        IReadOnlyList<TgcPatcher.SiteBox> boxes,
        IReadOnlyList<string> mapPaths)
    {
        var entries = new List<(string Label, int Index, string Tile)>();
        for (int i = 0; i < boxes.Count; i++)
        {
            var s = boxes[i];
            if (s.Tile.Length == 0) continue; // cannot locate its tile
            var tileMap = mapPaths.FirstOrDefault(m =>
                m.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(Path.GetFileNameWithoutExtension(m), s.Tile, StringComparison.OrdinalIgnoreCase));
            if (tileMap == null) continue;
            var label = MapDisplayHelpers.SiteLabelCore(s) + $"  @ {s.Tile}";
            entries.Add((label, i, tileMap));
        }
        MapDisplayHelpers.SortSiteEntries(entries);
        var result = new List<SiteEntry>(entries.Count);
        foreach (var en in entries) result.Add(new SiteEntry(en.Label, en.Index, en.Tile));
        return result;
    }
}
