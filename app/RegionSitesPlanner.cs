using System;
using System.Collections.Generic;
using System.Linq;

namespace SoD2MapViewer;

public sealed record RegionSitesPlan(bool Ok, string Status, IReadOnlyList<SiteEntry> Entries);

/// <summary>
/// WinForms-free planning for the region-sites dropdown: resolves the representative tile,
/// locates/parses the region TGC, and builds site entries. UI combo updates and status
/// assignment remain in MainForm.
/// </summary>
public static class RegionSitesPlanner
{
    public static RegionSitesPlan Plan(
        string regionKey,
        IReadOnlyList<string> mapPaths,
        Func<string, string?> findTgcPath,
        Func<string, IReadOnlyList<TgcPatcher.SiteBox>> readBoxes)
    {
        var anyMap = mapPaths.FirstOrDefault(m =>
            m.EndsWith(".umap", StringComparison.OrdinalIgnoreCase) &&
            string.Equals(MapRegions.FromMapPath(m)?.Key, regionKey, StringComparison.OrdinalIgnoreCase));
        if (anyMap == null)
            return new RegionSitesPlan(false, $"region '{regionKey}': no tile maps found.", Array.Empty<SiteEntry>());

        var tgcPath = findTgcPath(anyMap);
        if (tgcPath == null)
            return new RegionSitesPlan(false, $"region '{regionKey}': no .tgc tag database found.", Array.Empty<SiteEntry>());

        IReadOnlyList<TgcPatcher.SiteBox> boxes;
        try { boxes = readBoxes(tgcPath); }
        catch (Exception ex)
        {
            return new RegionSitesPlan(false, $"region '{regionKey}': tgc parse failed: {ex.Message}", Array.Empty<SiteEntry>());
        }

        var entries = SiteEntryBuilder.BuildForRegion(boxes, mapPaths);
        var regionDisplay = MapRegions.FromMapPath(anyMap)?.Display ?? regionKey;
        var status = $"region '{regionDisplay}': {entries.Count} site(s) across all tiles. " +
                     "Selecting a site loads its tile automatically and jumps to it.";
        return new RegionSitesPlan(true, status, entries);
    }
}
