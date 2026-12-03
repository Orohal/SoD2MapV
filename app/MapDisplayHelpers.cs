using System;
using System.Collections.Generic;
using System.Drawing;
using System.IO;
using System.Text.RegularExpressions;

namespace SoD2MapViewer;

public static class MapDisplayHelpers
{
    public static string TileNameFromPath(string path)
    {
        var name = Path.GetFileNameWithoutExtension(path ?? "");
        // strip LOD suffix (e.g. "faustite_x3_y2_LOD1" -> "faustite_x3_y2")
        var m = Regex.Match(name, @"^(.*_x\d+_y\d+)(?:_LOD\d+)?$", RegexOptions.IgnoreCase);
        return m.Success ? m.Groups[1].Value : name;
    }

    public static string SiteLabelCore(TgcPatcher.SiteBox s)
    {
        var outp = s.Tags?.Contains("Outpostable") ?? false;
        var type = string.IsNullOrEmpty(s.SiteType) ? "Site" : s.SiteType;
        var g = s.Guid.Length >= 8 ? s.Guid[..8] : s.Guid;
        return $"{(outp ? "OUT " : "")}{type} ({g})";
    }

    public static void SortSiteEntries(List<(string Label, int Index, string Tile)> entries)
    {
        // alphabetical by type name (OUT prefix ignored)
        entries.Sort((a, b) =>
        {
            var ta = a.Label.StartsWith("OUT ") ? a.Label[4..] : a.Label;
            var tb = b.Label.StartsWith("OUT ") ? b.Label[4..] : b.Label;
            return string.Compare(ta, tb, StringComparison.OrdinalIgnoreCase);
        });
    }

    public static string SiteSelectionStatus(string? siteType, bool outpostable, int count)
    {
        var tag = outpostable ? " (outpostable)" : "";
        return $"site {siteType}{tag} selected: {count} object(s) in the tile. " +
               "Drag in Move mode to relocate; 'Export mod .pak' writes map + tgc patch so the claim follows.";
    }

    private static readonly string[] CompassNames =
    {
        "N", "NNO", "NO", "ONO", "O", "OSO", "SO", "SSO",
        "S", "SSW", "SW", "WSW", "W", "WNW", "NW", "NNW",
    };

    // +X = Norden, +Y = Osten (im Spiel verifiziert); 16-teilige Windrose.
    // P22: duplicate of Orohal/SoD2InGameOverlay (src/overlay.cpp:Compass) — keep in sync.
    public static string CompassDirection(PointF p)
    {
        if (MathF.Abs(p.X) < 1f && MathF.Abs(p.Y) < 1f) return "–";
        double deg = Math.Atan2(p.Y, p.X) * 180.0 / Math.PI;
        if (deg < 0) deg += 360.0;
        // AwayFromZero matches C++ std::lround in Orohal/SoD2InGameOverlay/src/overlay.cpp.
        return CompassNames[(int)Math.Round(deg / 22.5, MidpointRounding.AwayFromZero) % 16];
    }
}
