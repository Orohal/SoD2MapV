using System;
using System.Collections.Generic;

namespace SoD2MapViewer;

public sealed record SetMapSitesPlan(IReadOnlyList<TgcPatcher.SiteBox> Sites, IReadOnlyList<SiteEntry> Entries);

/// <summary>
/// WinForms-free computation for per-map TGC sites and dropdown entries.
/// Preserves SetMap's try/catch -> empty-sites fallback.
/// </summary>
public static class SetMapSitesPlanner
{
    public static SetMapSitesPlan Compute(
        string mapPath,
        Func<string, string?> findTgcPath,
        Func<string, IReadOnlyList<TgcPatcher.SiteBox>> readBoxes,
        IReadOnlyList<MapObject> objects,
        float mapWorldOffsetX,
        float mapWorldOffsetY)
    {
        IReadOnlyList<TgcPatcher.SiteBox> sites;
        try
        {
            var tgcPath = findTgcPath(mapPath);
            sites = tgcPath != null ? readBoxes(tgcPath) : Array.Empty<TgcPatcher.SiteBox>();
        }
        catch
        {
            sites = Array.Empty<TgcPatcher.SiteBox>();
        }

        var currentTile = MapDisplayHelpers.TileNameFromPath(mapPath);
        var entries = SiteEntryBuilder.BuildForTile(sites, objects, currentTile, mapWorldOffsetX, mapWorldOffsetY);
        return new SetMapSitesPlan(sites, entries);
    }
}
