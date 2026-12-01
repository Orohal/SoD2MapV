using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;

namespace SoD2MapViewer;

public readonly record struct PlayerBreadcrumb(float X, float Y, float Z, string MapArchetype);

public interface IWorldTileOffsetSource
{
    bool TryGetWorldTileOffset(string mapPath, out int offsetXCm, out int offsetYCm);
}

public static class PlayerMapLocator
{
    public static string? FindBestMap(PlayerBreadcrumb pos, IReadOnlyList<string> mapPaths, IWorldTileOffsetSource offsets)
    {
        var arch = pos.MapArchetype ?? "";
        var paths = mapPaths.Where(p => p.EndsWith(".umap", StringComparison.OrdinalIgnoreCase)).ToList();
        if (paths.Count == 0) return null;

        // 1) direct filename token match from MapArchetype (e.g. tile name like faustite_x2_y3)
        if (!string.IsNullOrWhiteSpace(arch))
        {
            string best = "";
            int bestScore = 0;
            foreach (var p in paths)
            {
                var name = Path.GetFileNameWithoutExtension(p);
                if (name.Length < 4) continue;
                if (arch.IndexOf(name, StringComparison.OrdinalIgnoreCase) >= 0 && name.Length > bestScore)
                { best = p; bestScore = name.Length; }
            }
            if (bestScore >= 5) return best;
        }

        // 2) infer region, then pick tile whose world offset best contains the player position
        MapRegion? region = null;
        var a = arch.ToLowerInvariant();
        if (a.Contains("faustite") || a.Contains("trumbull")) region = MapRegions.All.FirstOrDefault(r => r.Key == "trumbull-valley");
        else if (a.Contains("amethyst") || a.Contains("cascade")) region = MapRegions.All.FirstOrDefault(r => r.Key == "cascade-hills");
        else if (a.Contains("basalt") || a.Contains("drucker")) region = MapRegions.All.FirstOrDefault(r => r.Key == "drucker-county");
        else if (a.Contains("copper") || a.Contains("meagher")) region = MapRegions.All.FirstOrDefault(r => r.Key == "meagher-valley");
        else if (a.Contains("danburite") || a.Contains("providence")) region = MapRegions.All.FirstOrDefault(r => r.Key == "providence-ridge");

        if (region == null) return null;
        var candidates = paths.Where(p => string.Equals(MapRegions.FromMapPath(p)?.Key, region.Key, StringComparison.OrdinalIgnoreCase)).ToList();
        if (candidates.Count == 0) return null;

        // world coords: use calibrated world if current save/cal context unknown here; pos.X/Y are save coords (cm).
        // best-effort: choose tile whose offset is closest with player "in front" of offset (local >= 0 small) - approximation.
        string? bestTile = null;
        double bestDist = double.MaxValue;
        foreach (var p in candidates)
        {
            try
            {
                if (!offsets.TryGetWorldTileOffset(p, out var ox, out var oy)) continue;
                var lx = pos.X - ox; var ly = pos.Y - oy;
                // prefer tiles where player lies within a plausible tile extent (~49600 cm) of the offset
                var inExtent = lx >= -10000 && lx <= 70000 && ly >= -10000 && ly <= 70000;
                var dist = Math.Abs(lx) + Math.Abs(ly);
                var score = inExtent ? dist : dist + 1e9;
                if (score < bestDist) { bestDist = score; bestTile = p; }
            }
            catch { }
        }
        return bestTile ?? candidates.FirstOrDefault();
    }
}
