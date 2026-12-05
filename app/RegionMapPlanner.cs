using System;
using System.Collections.Generic;
using System.Text.RegularExpressions;

namespace SoD2MapViewer;

public sealed record RegionTileRef(string MapPath, string TileName, int? TileX, int? TileY, bool IsLod);
public sealed record RegionMapPlan(string RegionKey, string RegionDisplay, IReadOnlyList<RegionTileRef> Tiles, IReadOnlyList<string> Warnings);

public static class RegionMapPlanner
{
    private static readonly Regex TileIndexRegex = new(@"_x(\d+)_y(\d+)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant);

    public static RegionMapPlan Build(string regionKey, IReadOnlyList<string> mapPaths, bool includeLods = false)
    {
        var key = regionKey ?? string.Empty;
        var display = MapRegions.FromKey(key)?.Display ?? key;
        var tiles = new List<RegionTileRef>();
        var warnings = new List<string>();

        if (mapPaths == null)
            return new RegionMapPlan(key, display, tiles, warnings);

        foreach (var path in mapPaths)
        {
            if (path == null)
                continue;

            if (!path.EndsWith(".umap", StringComparison.OrdinalIgnoreCase))
                continue;

            var pathRegionKey = MapRegions.FromMapPath(path)?.Key;
            if (!string.Equals(pathRegionKey, key, StringComparison.OrdinalIgnoreCase))
            {
                warnings.Add($"ignored (other region): {path}");
                continue;
            }

            var tileName = MapDisplayHelpers.TileNameFromPath(path);
            var isLod = path.Contains("_LOD", StringComparison.OrdinalIgnoreCase)
                        || tileName.Contains("_LOD", StringComparison.OrdinalIgnoreCase);
            if (isLod && !includeLods)
            {
                warnings.Add($"ignored (LOD): {path}");
                continue;
            }

            int? tileX = null;
            int? tileY = null;
            var match = TileIndexRegex.Match(tileName);
            if (match.Success
                && int.TryParse(match.Groups[1].Value, out var parsedX)
                && int.TryParse(match.Groups[2].Value, out var parsedY))
            {
                tileX = parsedX;
                tileY = parsedY;
            }
            else
            {
                warnings.Add($"no x/y tile index: {path}");
            }

            tiles.Add(new RegionTileRef(path, tileName, tileX, tileY, isLod));
        }

        tiles.Sort((a, b) =>
        {
            var ax = a.TileX ?? int.MaxValue;
            var bx = b.TileX ?? int.MaxValue;
            var cmp = ax.CompareTo(bx);
            if (cmp != 0) return cmp;
            var ay = a.TileY ?? int.MaxValue;
            var by = b.TileY ?? int.MaxValue;
            cmp = ay.CompareTo(by);
            if (cmp != 0) return cmp;
            return string.CompareOrdinal(a.MapPath, b.MapPath);
        });

        return new RegionMapPlan(key, display, tiles, warnings);
    }
}
